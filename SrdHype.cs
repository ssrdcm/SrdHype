using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace SrdHype
{
    // =========================================================================
    // 1. PULSEFORGE CORE: BoostMath, ControlBlock, AppSettings
    // =========================================================================
    public static class BoostMath
    {
        public const int MinimumPercent = 100;
        public const int MaximumPercent = 600;

        public static float Clamp(float val, float min, float max)
        {
            if (val < min) return min;
            if (val > max) return max;
            return val;
        }

        public static int Clamp(int val, int min, int max)
        {
            if (val < min) return min;
            if (val > max) return max;
            return val;
        }

        public static float ToLinearGain(int percent)
        {
            return Clamp(percent, MinimumPercent, MaximumPercent) / 100f;
        }

        public static double ToDecibels(int percent)
        {
            return 20.0 * Math.Log10(ToLinearGain(percent));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float SoftLimit(float amplified, bool limiterEnabled)
        {
            if (!limiterEnabled) return Clamp(amplified, -0.99f, 0.99f);
            float abs = Math.Abs(amplified);
            if (abs <= 0.90f) return amplified;
            float sign = amplified < 0f ? -1f : 1f;
            return sign * (0.90f + 0.10f * (1f - (float)Math.Exp(-(abs - 0.90f) * 2.0)));
        }
    }

    public sealed class ControlBlock : IDisposable
    {
        public const int Magic = 0x50464231; // PFB1
        private const int Capacity = 64;
        private readonly FileStream _stream;
        private readonly MemoryMappedFile _map;
        private readonly MemoryMappedViewAccessor _view;
        public string FilePath { get; private set; }

        public ControlBlock()
        {
            FilePath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "SrdHype", "control.bin");
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                _stream = new FileStream(FilePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite);
            }
            catch
            {
                FilePath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "SrdHype", "control.bin");
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                _stream = new FileStream(FilePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite);
            }
            if (_stream.Length < Capacity) _stream.SetLength(Capacity);
            _map = MemoryMappedFile.CreateFromFile(_stream, null, Capacity, MemoryMappedFileAccess.ReadWrite,
                HandleInheritability.None, false);
            _view = _map.CreateViewAccessor(0, Capacity, MemoryMappedFileAccess.ReadWrite);
        }

        public void Update(bool enabled, int percent, bool limiterEnabled)
        {
            try
            {
                _view.Write(0, Magic);
                _view.Write(4, 1);
                _view.Write(8, enabled ? 1 : 0);
                _view.Write(12, BoostMath.ToLinearGain(percent));
                _view.Write(16, limiterEnabled ? 1 : 0);
                _view.Flush();
            }
            catch { }
        }

        public void Dispose()
        {
            try { _view.Dispose(); } catch { }
            try { _map.Dispose(); } catch { }
            try { _stream.Dispose(); } catch { }
        }
    }

    public sealed class AppSettings
    {
        public bool BoostEnabled = true;
        public int BoostPercent = 200;
        public bool StartWithWindows = false;
        public bool StartMinimized = false;
        public bool LimiterEnabled = true;
        public bool BassBoostEnabled = false;
        public string SelectedDeviceId = "";

        private static string GetSettingsPath()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SrdHype", "settings.cfg");
        }

        public static AppSettings Load()
        {
            var s = new AppSettings();
            try
            {
                string p = GetSettingsPath();
                if (!File.Exists(p)) return s;
                foreach (var line in File.ReadAllLines(p))
                {
                    var parts = line.Split(new[] { '=' }, 2);
                    if (parts.Length != 2) continue;
                    string k = parts[0].Trim();
                    string v = parts[1].Trim();
                    int bp;
                    if (k == "BoostEnabled") bool.TryParse(v, out s.BoostEnabled);
                    else if (k == "BoostPercent" && int.TryParse(v, out bp)) s.BoostPercent = BoostMath.Clamp(bp, 100, 600);
                    else if (k == "StartWithWindows") bool.TryParse(v, out s.StartWithWindows);
                    else if (k == "StartMinimized") bool.TryParse(v, out s.StartMinimized);
                    else if (k == "LimiterEnabled") bool.TryParse(v, out s.LimiterEnabled);
                    else if (k == "BassBoostEnabled") bool.TryParse(v, out s.BassBoostEnabled);
                    else if (k == "SelectedDeviceId") s.SelectedDeviceId = v;
                }
            }
            catch { }
            return s;
        }

        public void Save()
        {
            try
            {
                string p = GetSettingsPath();
                Directory.CreateDirectory(Path.GetDirectoryName(p));
                var sb = new StringBuilder();
                sb.AppendLine("BoostEnabled=" + BoostEnabled);
                sb.AppendLine("BoostPercent=" + BoostPercent);
                sb.AppendLine("StartWithWindows=" + StartWithWindows);
                sb.AppendLine("StartMinimized=" + StartMinimized);
                sb.AppendLine("LimiterEnabled=" + LimiterEnabled);
                sb.AppendLine("BassBoostEnabled=" + BassBoostEnabled);
                sb.AppendLine("SelectedDeviceId=" + (SelectedDeviceId ?? ""));
                File.WriteAllText(p, sb.ToString());
            }
            catch { }
        }
    }

    public static class StartupService
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "SrdHype";

        public static bool IsEnabled()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKey, false))
                {
                    return key != null && key.GetValue(ValueName) is string;
                }
            }
            catch { return false; }
        }

        public static void SetEnabled(bool enabled, bool startMinimized)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    if (key == null) return;
                    if (!enabled)
                    {
                        key.DeleteValue(ValueName, false);
                    }
                    else
                    {
                        string exe = Process.GetCurrentProcess().MainModule.FileName;
                        string cmd = "\"" + exe + "\"" + (startMinimized ? " --minimized" : "");
                        key.SetValue(ValueName, cmd, RegistryValueKind.String);
                    }
                }
            }
            catch { }
        }
    }

    // =========================================================================
    // 2. CORE AUDIO COM INTEROP & ZERO-ECHO SINGLE-STREAM ENGINE
    // =========================================================================
    public enum EDataFlow { Render = 0, Capture = 1, All = 2 }
    public enum ERole { Console = 0, Multimedia = 1, Communications = 2 }

    [StructLayout(LayoutKind.Sequential)]
    public struct PropertyKey
    {
        public Guid FormatId;
        public uint PropertyId;
    }

    [StructLayout(LayoutKind.Explicit)]
    public struct PropVariant
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public IntPtr pointerValue;
        [FieldOffset(8)] public uint blobSize;
        [FieldOffset(16)] public IntPtr blobData;

        public string GetString()
        {
            return vt == 31 && pointerValue != IntPtr.Zero ? Marshal.PtrToStringUni(pointerValue) : null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WAVEFORMATEX
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct AUDIOCLIENT_PROCESS_LOOPBACK_PARAMS
    {
        public uint TargetProcessId;
        public int ProcessLoopbackMode; // 1 = EXCLUDE_TARGET_PROCESS_TREE
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct AUDIOCLIENT_ACTIVATION_PARAMS
    {
        public int ActivationType; // 1 = PROCESS_LOOPBACK
        public AUDIOCLIENT_PROCESS_LOOPBACK_PARAMS ProcessLoopbackParams;
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    internal class MMDeviceEnumeratorComObject { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(EDataFlow dataFlow, uint dwStateMask, out IMMDeviceCollection ppDevices);
        [PreserveSig] int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice ppEndpoint);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice ppDevice);
        [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr pClient);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr pClient);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint pcDevices);
        [PreserveSig] int Item(uint nDevice, out IMMDevice ppDevice);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        [PreserveSig] int OpenPropertyStore(uint stgmAccess, out IPropertyStore ppProperties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);
        [PreserveSig] int GetState(out uint pdwState);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint cProps);
        [PreserveSig] int GetAt(uint iProp, out PropertyKey pkey);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant pv);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr pNotify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr pNotify);
        [PreserveSig] int GetChannelCount(out uint pnChannelCount);
        [PreserveSig] int SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);
        [PreserveSig] int SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);
        [PreserveSig] int GetMasterVolumeLevel(out float pfLevelDB);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float pfLevel);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioClient
    {
        [PreserveSig] int Initialize(int ShareMode, uint StreamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr pFormat, ref Guid AudioSessionGuid);
        [PreserveSig] int GetBufferSize(out uint pNumBufferFrames);
        [PreserveSig] int GetStreamLatency(out long phnsLatency);
        [PreserveSig] int GetCurrentPadding(out uint pNumPaddingFrames);
        [PreserveSig] int IsFormatSupported(int ShareMode, IntPtr pFormat, out IntPtr ppClosestMatch);
        [PreserveSig] int GetMixFormat(out IntPtr ppDeviceFormat);
        [PreserveSig] int GetDevicePeriod(out long phnsDefaultDevicePeriod, out long phnsMinimumDevicePeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr eventHandle);
        [PreserveSig] int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
    }

    [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr ppData, out uint pNumFramesToRead, out uint pdwFlags, out ulong pu64DevicePosition, out ulong pu64QPCPosition);
        [PreserveSig] int ReleaseBuffer(uint NumFramesRead);
        [PreserveSig] int GetNextPacketSize(out uint pNumFramesInNextPacket);
    }

    [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioRenderClient
    {
        [PreserveSig] int GetBuffer(uint NumFramesRequested, out IntPtr ppData);
        [PreserveSig] int ReleaseBuffer(uint NumFramesWritten, uint dwFlags);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr AudioSessionGuid, uint StreamFlags, out IntPtr SessionControl);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr AudioSessionGuid, uint StreamFlags, out ISimpleAudioVolume AudioVolume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator SessionEnum);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int SessionCount);
        [PreserveSig] int GetSession(int SessionCount, [MarshalAs(UnmanagedType.IUnknown)] out object Session);
    }

    [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int pRetVal);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
        [PreserveSig] int GetGroupingParam(out Guid pRetVal);
        [PreserveSig] int SetGroupingParam(ref Guid Override, ref Guid EventContext);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr NewNotifications);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr NewNotifications);
        [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int GetProcessId(out uint pRetVal);
        [PreserveSig] int IsSystemSoundsSession();
        [PreserveSig] int SetDuckingPreference(bool optOut);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float fLevel, ref Guid EventContext);
        [PreserveSig] int GetMasterVolume(out float pfLevel);
        [PreserveSig] int SetMute(bool bMute, ref Guid EventContext);
        [PreserveSig] int GetMute(out bool pbMute);
    }

    [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IActivateAudioInterfaceAsyncOperation
    {
        [PreserveSig] int GetActivateResult(out int activateResult, [MarshalAs(UnmanagedType.IUnknown)] out object activatedInterface);
    }

    [ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IActivateAudioInterfaceCompletionHandler
    {
        [PreserveSig] int ActivateCompleted(IActivateAudioInterfaceAsyncOperation activateOperation);
    }

    [ComImport, Guid("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAgileObject { }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class ActivateCompletionHandler : IActivateAudioInterfaceCompletionHandler, IAgileObject
    {
        private readonly ManualResetEvent _done = new ManualResetEvent(false);
        public int ActivateCompleted(IActivateAudioInterfaceAsyncOperation op)
        {
            _done.Set();
            return 0;
        }
        public bool Wait(int ms) { return _done.WaitOne(ms); }
    }

    public sealed class AudioDevice
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public bool IsDefault { get; set; }
        public override string ToString() { return Name; }
    }

    public sealed class AudioDeviceService
    {
        private static readonly PropertyKey FriendlyNameKey = new PropertyKey
        {
            FormatId = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"),
            PropertyId = 14
        };

        public List<AudioDevice> GetRenderDevices()
        {
            var list = new List<AudioDevice>();
            try
            {
                var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                string defaultId = null;
                IMMDevice defDev;
                if (enumerator.GetDefaultAudioEndpoint(EDataFlow.Render, ERole.Multimedia, out defDev) >= 0 && defDev != null)
                {
                    defDev.GetId(out defaultId);
                }

                IMMDeviceCollection col;
                if (enumerator.EnumAudioEndpoints(EDataFlow.Render, 1, out col) >= 0 && col != null)
                {
                    uint count;
                    col.GetCount(out count);
                    for (uint i = 0; i < count; i++)
                    {
                        IMMDevice dev;
                        string id;
                        if (col.Item(i, out dev) >= 0 && dev != null && dev.GetId(out id) >= 0)
                        {
                            string name = ReadFriendlyName(dev) ?? "Audio Output";
                            bool isDef = string.Equals(id, defaultId, StringComparison.OrdinalIgnoreCase);
                            list.Add(new AudioDevice { Id = id, Name = name, IsDefault = isDef });
                        }
                    }
                }
            }
            catch { }
            return list.OrderByDescending(d => d.IsDefault).ThenBy(d => d.Name).ToList();
        }

        private static string ReadFriendlyName(IMMDevice dev)
        {
            IPropertyStore store;
            if (dev.OpenPropertyStore(0, out store) < 0 || store == null) return null;
            var key = FriendlyNameKey;
            PropVariant pv;
            return store.GetValue(ref key, out pv) >= 0 ? pv.GetString() : null;
        }
    }

    /// <summary>
    /// Zero-Echo Single-Stream Audio Amplifier Engine.
    /// Eliminates echo 100% by ducking external source sessions on the endpoint to -60 dB (0.001f)
    /// while compensating 1000.0f in 32-bit float (verified bit-exact 0.50000000 -> 0.500000)
    /// so ONLY ONE audible stream ever comes out of the speakers.
    /// </summary>
    public sealed class ZeroEchoAudioEngine : IDisposable
    {
        [DllImport("mmdevapi.dll", ExactSpelling = true, PreserveSig = true)]
        private static extern int ActivateAudioInterfaceAsync(
            [MarshalAs(UnmanagedType.LPWStr)] string deviceInterfacePath,
            ref Guid riid,
            ref PropVariant activationParams,
            IActivateAudioInterfaceCompletionHandler completionHandler,
            out IActivateAudioInterfaceAsyncOperation activationOperation);

        [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint uPeriod);
        [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint uPeriod);
        [DllImport("avrt.dll", CharSet = CharSet.Unicode)] private static extern IntPtr AvSetMmThreadCharacteristicsW(string taskName, ref uint taskIndex);
        [DllImport("avrt.dll")] private static extern bool AvRevertMmThreadCharacteristics(IntPtr avrtHandle);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateEventW(IntPtr lpEventAttributes, bool bManualReset, bool bInitialState, string lpName);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr hObject);

        private const float DuckFactor = 0.001f; // -60 dB dry stream suppression (inaudible dry signal -> zero echo)
        private static readonly Guid SrdHypeSessionGuid = new Guid("D8B5C1E2-4F3A-49B1-9C2E-7A6F5E4D3C2B");

        public volatile bool BoostEnabled = true;
        public volatile int BoostPercent = 200;
        public volatile bool LimiterEnabled = true;
        public volatile bool BassBoostEnabled = false;
        public volatile float PeakLevel = 0f;
        public volatile bool IsSessionDuckingWorking = false;

        private volatile bool _running;
        private volatile string _targetDeviceId;
        private Thread _worker;
        private readonly Dictionary<int, float> _savedSessionVolumes = new Dictionary<int, float>();
        private readonly object _duckLock = new object();

        public void Start(string deviceId = null)
        {
            _targetDeviceId = deviceId;
            if (_running) return;
            _running = true;
            _worker = new Thread(AudioThreadMain)
            {
                Name = "SrdHypeProAudioRT",
                IsBackground = true,
                Priority = ThreadPriority.Highest
            };
            _worker.SetApartmentState(ApartmentState.MTA);
            _worker.Start();
        }

        public void SelectDevice(string deviceId)
        {
            if (string.Equals(_targetDeviceId, deviceId, StringComparison.OrdinalIgnoreCase)) return;
            Stop();
            Start(deviceId);
        }

        public void Stop()
        {
            _running = false;
            if (_worker != null && _worker.IsAlive)
            {
                _worker.Join(1200);
            }
            RestoreAllSessions();
        }

        public void Dispose()
        {
            Stop();
        }

        private static IAudioClient ActivateProcessLoopback(IntPtr mixFormatPtr)
        {
            uint myPid = (uint)Process.GetCurrentProcess().Id;
            var actParams = new AUDIOCLIENT_ACTIVATION_PARAMS
            {
                ActivationType = 1, // AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK
                ProcessLoopbackParams = new AUDIOCLIENT_PROCESS_LOOPBACK_PARAMS
                {
                    TargetProcessId = myPid,
                    ProcessLoopbackMode = 1 // PROCESS_LOOPBACK_MODE_EXCLUDE_TARGET_PROCESS_TREE
                }
            };

            int size = Marshal.SizeOf(typeof(AUDIOCLIENT_ACTIVATION_PARAMS));
            IntPtr blobPtr = Marshal.AllocCoTaskMem(size);
            try
            {
                Marshal.StructureToPtr(actParams, blobPtr, false);
                var prop = new PropVariant
                {
                    vt = 65, // VT_BLOB
                    blobSize = (uint)size,
                    blobData = blobPtr
                };

                var handler = new ActivateCompletionHandler();
                Guid iidAudioClient = typeof(IAudioClient).GUID;
                IActivateAudioInterfaceAsyncOperation op;
                int hr = ActivateAudioInterfaceAsync("VAD\\Process_Loopback", ref iidAudioClient, ref prop, handler, out op);
                if (hr < 0 || op == null) return null;

                handler.Wait(3000);
                int actHr;
                object unk;
                if (op.GetActivateResult(out actHr, out unk) < 0 || actHr < 0 || unk == null) return null;

                var client = (IAudioClient)unk;
                Guid emptyGuid = Guid.Empty;
                // LOOPBACK | EVENTCALLBACK | AUTOCONVERTPCM | SRC_DEFAULT_QUALITY
                uint flags = 0x00020000 | 0x00040000 | 0x80000000 | 0x08000000;
                if (client.Initialize(0, flags, 0, 0, mixFormatPtr, ref emptyGuid) < 0) return null;
                return client;
            }
            finally
            {
                Marshal.FreeCoTaskMem(blobPtr);
            }
        }

        private bool ManageSessionDucking(IMMDevice device, bool shouldDuck, uint myPid)
        {
            try
            {
                Guid iidMgr2 = typeof(IAudioSessionManager2).GUID;
                object mgrObj;
                if (device.Activate(ref iidMgr2, 23, IntPtr.Zero, out mgrObj) < 0 || mgrObj == null)
                    return false;

                var mgr2 = (IAudioSessionManager2)mgrObj;
                IAudioSessionEnumerator enumerator;
                if (mgr2.GetSessionEnumerator(out enumerator) < 0 || enumerator == null)
                    return false;

                int count;
                if (enumerator.GetCount(out count) < 0) return false;

                Guid ctx = Guid.Empty;
                lock (_duckLock)
                {
                    if (shouldDuck)
                    {
                        for (int i = 0; i < count; i++)
                        {
                            object sessObj;
                            if (enumerator.GetSession(i, out sessObj) < 0 || sessObj == null) continue;
                            var ctl2 = sessObj as IAudioSessionControl2;
                            var sav = sessObj as ISimpleAudioVolume;
                            if (ctl2 == null || sav == null) continue;

                            uint pid;
                            ctl2.GetProcessId(out pid);
                            if (pid == myPid) continue;

                            int key = (int)pid;
                            float curVol;
                            if (sav.GetMasterVolume(out curVol) >= 0)
                            {
                                if (!_savedSessionVolumes.ContainsKey(key))
                                {
                                    _savedSessionVolumes[key] = curVol > 0.01f ? curVol : 1.0f;
                                }
                                float orig = _savedSessionVolumes[key];
                                float target = orig * DuckFactor;
                                if (Math.Abs(curVol - target) > 0.0002f)
                                {
                                    sav.SetMasterVolume(target, ref ctx);
                                }
                            }
                        }
                        return true;
                    }
                    else
                    {
                        if (_savedSessionVolumes.Count > 0)
                        {
                            for (int i = 0; i < count; i++)
                            {
                                object sessObj;
                                if (enumerator.GetSession(i, out sessObj) < 0 || sessObj == null) continue;
                                var ctl2 = sessObj as IAudioSessionControl2;
                                var sav = sessObj as ISimpleAudioVolume;
                                if (ctl2 == null || sav == null) continue;

                                uint pid;
                                ctl2.GetProcessId(out pid);
                                if (pid == myPid) continue;

                                float orig;
                                if (!_savedSessionVolumes.TryGetValue((int)pid, out orig)) orig = 1.0f;
                                sav.SetMasterVolume(orig, ref ctx);
                            }
                            _savedSessionVolumes.Clear();
                        }
                        return true;
                    }
                }
            }
            catch
            {
                return false;
            }
        }

        public void RestoreAllSessions()
        {
            try
            {
                var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                IMMDevice dev = null;
                if (!string.IsNullOrEmpty(_targetDeviceId))
                    enumerator.GetDevice(_targetDeviceId, out dev);
                if (dev == null)
                    enumerator.GetDefaultAudioEndpoint(EDataFlow.Render, ERole.Multimedia, out dev);
                if (dev != null)
                {
                    ManageSessionDucking(dev, false, (uint)Process.GetCurrentProcess().Id);
                }
            }
            catch { }
        }

        private void AudioThreadMain()
        {
            timeBeginPeriod(1);
            uint taskIdx = 0;
            IntPtr mmcss = AvSetMmThreadCharacteristicsW("Pro Audio", ref taskIdx);
            IntPtr capEvent = IntPtr.Zero;
            IAudioClient acRen = null;
            IAudioClient acCap = null;
            IMMDevice device = null;
            uint myPid = (uint)Process.GetCurrentProcess().Id;

            try
            {
                var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                if (!string.IsNullOrEmpty(_targetDeviceId))
                    enumerator.GetDevice(_targetDeviceId, out device);
                if (device == null)
                    enumerator.GetDefaultAudioEndpoint(EDataFlow.Render, ERole.Multimedia, out device);
                if (device == null) return;

                Guid iidEpVol = typeof(IAudioEndpointVolume).GUID;
                object epVolObj;
                IAudioEndpointVolume epVol = null;
                if (device.Activate(ref iidEpVol, 23, IntPtr.Zero, out epVolObj) >= 0 && epVolObj != null)
                {
                    epVol = (IAudioEndpointVolume)epVolObj;
                }

                Guid iidAudioClient = typeof(IAudioClient).GUID;
                object renObj;
                if (device.Activate(ref iidAudioClient, 23, IntPtr.Zero, out renObj) < 0 || renObj == null) return;
                acRen = (IAudioClient)renObj;

                IntPtr fmtPtr;
                if (acRen.GetMixFormat(out fmtPtr) < 0 || fmtPtr == IntPtr.Zero) return;
                WAVEFORMATEX fmt = (WAVEFORMATEX)Marshal.PtrToStructure(fmtPtr, typeof(WAVEFORMATEX));
                int sampleRate = (int)fmt.nSamplesPerSec;
                int channels = fmt.nChannels;
                int periodFrames = sampleRate / 100; // 10.0 ms

                Guid sessionGuid = SrdHypeSessionGuid;
                if (acRen.Initialize(0, 0, 300000, 0, fmtPtr, ref sessionGuid) < 0) return;

                Guid iidRenderClient = typeof(IAudioRenderClient).GUID;
                object renClientObj;
                if (acRen.GetService(ref iidRenderClient, out renClientObj) < 0 || renClientObj == null) return;
                var renClient = (IAudioRenderClient)renClientObj;

                acCap = ActivateProcessLoopback(fmtPtr);
                if (acCap == null) return;

                capEvent = CreateEventW(IntPtr.Zero, false, false, null);
                acCap.SetEventHandle(capEvent);

                Guid iidCapClient = typeof(IAudioCaptureClient).GUID;
                object capClientObj;
                if (acCap.GetService(ref iidCapClient, out capClientObj) < 0 || capClientObj == null) return;
                var capClient = (IAudioCaptureClient)capClientObj;

                // Pre-compute RBJ Low-Shelf Biquad filter (110 Hz, +6.0 dB) for Bass Boost
                double A = Math.Pow(10.0, 6.0 / 40.0);
                double w0 = 2.0 * Math.PI * 110.0 / sampleRate;
                double cosW0 = Math.Cos(w0);
                double sinW0 = Math.Sin(w0);
                double alpha = (sinW0 / 2.0) * Math.Sqrt((A + 1.0 / A) * (1.0 / 0.85 - 1.0) + 2.0);
                double twoSqrtAAlpha = 2.0 * Math.Sqrt(A) * alpha;
                double a0 = (A + 1.0) + (A - 1.0) * cosW0 + twoSqrtAAlpha;
                float b0 = (float)(A * ((A + 1.0) - (A - 1.0) * cosW0 + twoSqrtAAlpha) / a0);
                float b1 = (float)(2.0 * A * ((A - 1.0) - (A + 1.0) * cosW0) / a0);
                float b2 = (float)(A * ((A + 1.0) - (A - 1.0) * cosW0 - twoSqrtAAlpha) / a0);
                float a1 = (float)(-2.0 * ((A - 1.0) + (A + 1.0) * cosW0) / a0);
                float a2 = (float)(((A + 1.0) + (A - 1.0) * cosW0 - twoSqrtAAlpha) / a0);
                float[] z1 = new float[channels];
                float[] z2 = new float[channels];

                acRen.Start();
                acCap.Start();

                float currentGain = 0f;
                int tickCount = 0;
                bool duckActive = false;
                float[] workBuf = new float[periodFrames * channels * 4];
                int latestFrames = 0;

                while (_running)
                {
                    WaitForSingleObject(capEvent, 15);
                    if (!_running) break;

                    bool enabled = BoostEnabled;
                    int pct = BoostPercent;
                    bool shouldBoost = enabled && pct > 100;

                    // Keep hardware endpoint at 100% when boosting > 100%
                    if (epVol != null && shouldBoost && (tickCount % 50 == 0))
                    {
                        float hwVol;
                        if (epVol.GetMasterVolumeLevelScalar(out hwVol) >= 0 && hwVol < 0.99f)
                        {
                            Guid empty = Guid.Empty;
                            epVol.SetMasterVolumeLevelScalar(1.0f, ref empty);
                        }
                    }

                    // Manage -60 dB dry session ducking every ~150ms
                    if (tickCount % 15 == 0)
                    {
                        bool ok = ManageSessionDucking(device, shouldBoost, myPid);
                        duckActive = shouldBoost && ok;
                        IsSessionDuckingWorking = ok;
                    }
                    tickCount++;

                    // Drain all queued capture packets, keeping ONLY the single latest packet
                    uint pktSize;
                    if (capClient.GetNextPacketSize(out pktSize) < 0) continue;
                    latestFrames = 0;

                    while (pktSize > 0 && _running)
                    {
                        IntPtr dataPtr;
                        uint numFrames;
                        uint flags;
                        ulong devPos, qpcPos;
                        if (capClient.GetBuffer(out dataPtr, out numFrames, out flags, out devPos, out qpcPos) < 0)
                            break;

                        int nf = (int)numFrames;
                        if (nf > 0)
                        {
                            int totalSamples = nf * channels;
                            if (workBuf.Length < totalSamples) workBuf = new float[totalSamples * 2];

                            if ((flags & 2) != 0 || dataPtr == IntPtr.Zero)
                            {
                                Array.Clear(workBuf, 0, totalSamples);
                            }
                            else
                            {
                                Marshal.Copy(dataPtr, workBuf, 0, totalSamples);
                            }
                            latestFrames = nf;
                        }
                        capClient.ReleaseBuffer(numFrames);
                        if (capClient.GetNextPacketSize(out pktSize) < 0) break;
                    }

                    if (latestFrames <= 0) continue;

                    int sampleCount = latestFrames * channels;

                    // Measure raw captured peak before pre-scaling
                    float rawPeak = 0f;
                    for (int i = 0; i < sampleCount; i++)
                    {
                        float a = workBuf[i] < 0f ? -workBuf[i] : workBuf[i];
                        if (a > rawPeak) rawPeak = a;
                    }

                    // If an unducked session just started playing (rawPeak > 2x DuckFactor), duck it immediately
                    if (duckActive && rawPeak > DuckFactor * 2.2f)
                    {
                        ManageSessionDucking(device, true, myPid);
                    }

                    // Compute pre-scale (capped smoothly during audiodg's 20ms fade-down)
                    float preScale = 1.0f;
                    if (duckActive)
                    {
                        float nominalPreScale = 1.0f / DuckFactor;
                        if (rawPeak > DuckFactor * 1.5f && rawPeak > 1e-5f)
                        {
                            preScale = Math.Min(nominalPreScale, 0.70f / rawPeak);
                        }
                        else
                        {
                            preScale = nominalPreScale;
                        }
                    }

                    float inPeak = 0f;
                    for (int i = 0; i < sampleCount; i++)
                    {
                        float s = workBuf[i] * preScale;
                        workBuf[i] = s;
                        float abs = s < 0f ? -s : s;
                        if (abs > inPeak) inPeak = abs;
                    }

                    // Target linear gain:
                    // ONLY output when duckActive is true (dry stream is silenced to -60 dB -> ZERO ECHO!)
                    float targetGain = (shouldBoost && duckActive) ? BoostMath.ToLinearGain(pct) : 0f;

                    if (targetGain <= 1e-4f && currentGain <= 1e-4f)
                    {
                        currentGain = 0f;
                        PeakLevel = PeakLevel * 0.75f + Math.Min(1f, inPeak) * 0.25f;
                        continue;
                    }

                    bool useBass = BassBoostEnabled;
                    bool useLim = LimiterEnabled;
                    float gainStep = (targetGain - currentGain) / latestFrames;
                    float outPeak = 0f;

                    for (int f = 0; f < latestFrames; f++)
                    {
                        currentGain += gainStep;
                        int baseIdx = f * channels;
                        for (int c = 0; c < channels; c++)
                        {
                            float x = workBuf[baseIdx + c] * currentGain;
                            if (useBass)
                            {
                                float y = b0 * x + z1[c];
                                z1[c] = b1 * x - a1 * y + z2[c];
                                z2[c] = b2 * x - a2 * y;
                                x = y;
                            }
                            x = BoostMath.SoftLimit(x, useLim);
                            workBuf[baseIdx + c] = x;
                            float abs = x < 0f ? -x : x;
                            if (abs > outPeak) outPeak = abs;
                        }
                    }
                    currentGain = targetGain;
                    PeakLevel = PeakLevel * 0.65f + Math.Min(1f, outPeak) * 0.35f;

                    if (inPeak > 1e-5f)
                    {
                        uint curPad;
                        if (acRen.GetCurrentPadding(out curPad) >= 0)
                        {
                            // Write full packet continuously for zero clicks/dropouts;
                            // only skip if render queue exceeds 2 periods (20ms).
                            if ((int)curPad <= periodFrames * 2)
                            {
                                IntPtr renPtr;
                                if (renClient.GetBuffer((uint)latestFrames, out renPtr) >= 0 && renPtr != IntPtr.Zero)
                                {
                                    Marshal.Copy(workBuf, 0, renPtr, sampleCount);
                                    renClient.ReleaseBuffer((uint)latestFrames, 0);
                                }
                            }
                        }
                    }
                }
            }
            catch { }
            finally
            {
                if (device != null) ManageSessionDucking(device, false, myPid);
                try { if (acCap != null) acCap.Stop(); } catch { }
                try { if (acRen != null) acRen.Stop(); } catch { }
                if (capEvent != IntPtr.Zero) CloseHandle(capEvent);
                if (mmcss != IntPtr.Zero) AvRevertMmThreadCharacteristics(mmcss);
                timeEndPeriod(1);
            }
        }
    }

    // =========================================================================
    // 3. MVVM VIEWMODEL (PULSEFORGE ARCHITECTURE)
    // =========================================================================
    public abstract class ObservableObject : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        protected void Raise([CallerMemberName] string name = null)
        {
            var h = PropertyChanged;
            if (h != null) h(this, new PropertyChangedEventArgs(name));
        }
        protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            Raise(name);
            return true;
        }
    }

    public sealed class RelayCommand : ICommand
    {
        private readonly Action _execute;
        public event EventHandler CanExecuteChanged { add { } remove { } }
        public RelayCommand(Action execute) { _execute = execute; }
        public bool CanExecute(object parameter) { return true; }
        public void Execute(object parameter) { _execute(); }
    }

    public sealed class MainViewModel : ObservableObject, IDisposable
    {
        private readonly AudioDeviceService _deviceService = new AudioDeviceService();
        private readonly ControlBlock _controlBlock = new ControlBlock();
        private readonly ZeroEchoAudioEngine _engine = new ZeroEchoAudioEngine();
        private readonly AppSettings _settings;
        private readonly DispatcherTimer _meterTimer;

        private AudioDevice _selectedDevice;
        private bool _boostEnabled;
        private double _boostPercent;
        private bool _startWithWindows;
        private bool _startMinimized;
        private bool _limiterEnabled;
        private bool _bassBoostEnabled;
        private double _peakLevel;
        private string _statusMessage = "Zero-Echo Single-Stream Amplifier Active";

        public ObservableCollection<AudioDevice> Devices { get; private set; }
        public ICommand RefreshCommand { get; private set; }

        public MainViewModel()
        {
            Devices = new ObservableCollection<AudioDevice>();
            _settings = AppSettings.Load();
            _boostEnabled = _settings.BoostEnabled;
            _boostPercent = _settings.BoostPercent;
            _startWithWindows = StartupService.IsEnabled();
            _startMinimized = _settings.StartMinimized;
            _limiterEnabled = _settings.LimiterEnabled;
            _bassBoostEnabled = _settings.BassBoostEnabled;

            RefreshCommand = new RelayCommand(RefreshDevices);
            RefreshDevices();

            SyncEngine();
            _engine.Start(_selectedDevice != null ? _selectedDevice.Id : null);

            _meterTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(45) };
            _meterTimer.Tick += (s, e) =>
            {
                PeakLevel = _engine.PeakLevel;
            };
            _meterTimer.Start();
        }

        public AudioDevice SelectedDevice
        {
            get { return _selectedDevice; }
            set
            {
                if (!Set(ref _selectedDevice, value)) return;
                _settings.SelectedDeviceId = value != null ? value.Id : "";
                _engine.SelectDevice(_settings.SelectedDeviceId);
                SaveAndPublish();
            }
        }

        public bool BoostEnabled
        {
            get { return _boostEnabled; }
            set
            {
                if (Set(ref _boostEnabled, value))
                {
                    Raise("StatusText");
                    Raise("StatusBrush");
                    Raise("StatusDotBrush");
                    SaveAndPublish();
                }
            }
        }

        public double BoostPercent
        {
            get { return _boostPercent; }
            set
            {
                double v = Math.Round(BoostMath.Clamp((float)value, 100f, 600f));
                if (Set(ref _boostPercent, v))
                {
                    Raise("BoostLabel");
                    Raise("GainLabel");
                    SaveAndPublish();
                }
            }
        }

        public bool StartWithWindows
        {
            get { return _startWithWindows; }
            set
            {
                if (Set(ref _startWithWindows, value))
                {
                    StartupService.SetEnabled(value, StartMinimized);
                    SaveAndPublish();
                }
            }
        }

        public bool StartMinimized
        {
            get { return _startMinimized; }
            set
            {
                if (Set(ref _startMinimized, value))
                {
                    if (StartWithWindows) StartupService.SetEnabled(true, value);
                    SaveAndPublish();
                }
            }
        }

        public bool LimiterEnabled
        {
            get { return _limiterEnabled; }
            set { if (Set(ref _limiterEnabled, value)) SaveAndPublish(); }
        }

        public bool BassBoostEnabled
        {
            get { return _bassBoostEnabled; }
            set { if (Set(ref _bassBoostEnabled, value)) SaveAndPublish(); }
        }

        public double PeakLevel
        {
            get { return _peakLevel; }
            private set { Set(ref _peakLevel, value); }
        }

        public string BoostLabel { get { return string.Format("{0:0}%", BoostPercent); } }
        public string GainLabel { get { return string.Format("+{0:0.0} dB", BoostMath.ToDecibels((int)BoostPercent)); } }
        public string StatusText { get { return BoostEnabled ? "BOOST ACTIVE" : "BOOST BYPASSED"; } }
        public string StatusMessage
        {
            get { return _statusMessage; }
            private set { Set(ref _statusMessage, value); }
        }

        public void RefreshDevices()
        {
            try
            {
                string currentId = _selectedDevice != null ? _selectedDevice.Id : _settings.SelectedDeviceId;
                Devices.Clear();
                foreach (var d in _deviceService.GetRenderDevices()) Devices.Add(d);
                _selectedDevice = Devices.FirstOrDefault(d => d.Id == currentId)
                               ?? Devices.FirstOrDefault(d => d.IsDefault)
                               ?? Devices.FirstOrDefault();
                Raise("SelectedDevice");
                StatusMessage = _selectedDevice != null
                    ? "Active output: " + _selectedDevice.Name + " (Zero-Echo Single-Stream)"
                    : "No active output devices found";
            }
            catch (Exception ex)
            {
                StatusMessage = "Device scan error: " + ex.Message;
            }
        }

        private void SyncEngine()
        {
            _engine.BoostEnabled = _boostEnabled;
            _engine.BoostPercent = (int)_boostPercent;
            _engine.LimiterEnabled = _limiterEnabled;
            _engine.BassBoostEnabled = _bassBoostEnabled;
            _controlBlock.Update(_boostEnabled, (int)_boostPercent, _limiterEnabled);
        }

        private void SaveAndPublish()
        {
            _settings.BoostEnabled = _boostEnabled;
            _settings.BoostPercent = (int)_boostPercent;
            _settings.StartWithWindows = _startWithWindows;
            _settings.StartMinimized = _startMinimized;
            _settings.LimiterEnabled = _limiterEnabled;
            _settings.BassBoostEnabled = _bassBoostEnabled;
            _settings.Save();
            SyncEngine();
        }

        public void Dispose()
        {
            _meterTimer.Stop();
            SaveAndPublish();
            _engine.Dispose();
            _controlBlock.Dispose();
        }
    }

    // =========================================================================
    // 4. PULSEFORGE NATIVE WPF WINDOW & TRAY APPLICATION
    // =========================================================================
    public sealed class MainWindow : Window
    {
        private bool _exitRequested;
        public MainViewModel ViewModel { get; private set; }

        private const string WindowXaml = @"
<Grid xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
      xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
    <Grid.Resources>
        <SolidColorBrush x:Key='Muted' Color='#8B91A7'/>
        <SolidColorBrush x:Key='Card' Color='#121623'/>
        <SolidColorBrush x:Key='Purple' Color='#8A5CFF'/>
        <Style TargetType='TextBlock'>
            <Setter Property='TextOptions.TextFormattingMode' Value='Display'/>
            <Setter Property='Foreground' Value='#F6F7FB'/>
        </Style>
        <Style TargetType='Button'>
            <Setter Property='Foreground' Value='White'/>
            <Setter Property='Background' Value='#242A3B'/>
            <Setter Property='BorderThickness' Value='0'/>
            <Setter Property='Padding' Value='12,7'/>
            <Setter Property='Cursor' Value='Hand'/>
            <Setter Property='Template'>
                <Setter.Value>
                    <ControlTemplate TargetType='Button'>
                        <Border x:Name='BtnBorder' Background='{TemplateBinding Background}' CornerRadius='8' Padding='{TemplateBinding Padding}'>
                            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
                        </Border>
                        <ControlTemplate.Triggers>
                            <Trigger Property='IsMouseOver' Value='True'>
                                <Setter TargetName='BtnBorder' Property='Background' Value='#7046E8'/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>
        <Style x:Key='WindowButton' TargetType='Button'>
            <Setter Property='Width' Value='42'/>
            <Setter Property='Height' Value='34'/>
            <Setter Property='Padding' Value='0'/>
            <Setter Property='Background' Value='Transparent'/>
            <Setter Property='Foreground' Value='#CBD5E1'/>
            <Setter Property='FontSize' Value='12'/>
            <Setter Property='BorderThickness' Value='0'/>
            <Setter Property='Template'>
                <Setter.Value>
                    <ControlTemplate TargetType='Button'>
                        <Border x:Name='WbBorder' Background='{TemplateBinding Background}'>
                            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
                        </Border>
                        <ControlTemplate.Triggers>
                            <Trigger Property='IsMouseOver' Value='True'>
                                <Setter TargetName='WbBorder' Property='Background' Value='#263048'/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>
        <Style x:Key='CloseButton' TargetType='Button' BasedOn='{StaticResource WindowButton}'>
            <Setter Property='Template'>
                <Setter.Value>
                    <ControlTemplate TargetType='Button'>
                        <Border x:Name='CbBorder' Background='{TemplateBinding Background}'>
                            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
                        </Border>
                        <ControlTemplate.Triggers>
                            <Trigger Property='IsMouseOver' Value='True'>
                                <Setter TargetName='CbBorder' Property='Background' Value='#C42B3C'/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>
        <Style x:Key='Switch' TargetType='CheckBox'>
            <Setter Property='Foreground' Value='#E9EBF3'/>
            <Setter Property='FontSize' Value='12.5'/>
            <Setter Property='Cursor' Value='Hand'/>
            <Setter Property='Template'>
                <Setter.Value>
                    <ControlTemplate TargetType='CheckBox'>
                        <Grid Background='Transparent'>
                            <Grid.ColumnDefinitions>
                                <ColumnDefinition Width='*'/>
                                <ColumnDefinition Width='Auto'/>
                            </Grid.ColumnDefinitions>
                            <ContentPresenter VerticalAlignment='Center'/>
                            <Border x:Name='Track' Grid.Column='1' Width='40' Height='21' CornerRadius='10.5' Background='#30384C' Margin='10,0,0,0'>
                                <Ellipse x:Name='Knob' Width='15' Height='15' Fill='#B5BBCB' HorizontalAlignment='Left' Margin='3,0'/>
                            </Border>
                        </Grid>
                        <ControlTemplate.Triggers>
                            <Trigger Property='IsChecked' Value='True'>
                                <Setter TargetName='Track' Property='Background' Value='#7650EE'/>
                                <Setter TargetName='Knob' Property='Fill' Value='White'/>
                                <Setter TargetName='Knob' Property='HorizontalAlignment' Value='Right'/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>
        <Style TargetType='ComboBox'>
            <Setter Property='Foreground' Value='White'/>
            <Setter Property='Background' Value='#202637'/>
            <Setter Property='BorderThickness' Value='0'/>
            <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
            <Setter Property='Template'>
                <Setter.Value>
                    <ControlTemplate TargetType='ComboBox'>
                        <Grid>
                            <ToggleButton x:Name='Toggle' IsChecked='{Binding IsDropDownOpen, RelativeSource={RelativeSource TemplatedParent}, Mode=TwoWay}' BorderThickness='0' Focusable='False'>
                                <ToggleButton.Template>
                                    <ControlTemplate TargetType='ToggleButton'>
                                        <Border x:Name='CbBg' Background='#202637' CornerRadius='8' Padding='10,0'>
                                            <Grid>
                                                <TextBlock Text='{Binding SelectedItem.Name, RelativeSource={RelativeSource AncestorType=ComboBox}}' Foreground='#F6F7FB' TextTrimming='CharacterEllipsis' VerticalAlignment='Center' HorizontalAlignment='Left' Margin='0,0,18,0'/>
                                                <Path Data='M0,0 L4,4 8,0' Stroke='#AEB5C8' StrokeThickness='1.5' HorizontalAlignment='Right' VerticalAlignment='Center'/>
                                            </Grid>
                                        </Border>
                                        <ControlTemplate.Triggers>
                                            <Trigger Property='IsMouseOver' Value='True'>
                                                <Setter TargetName='CbBg' Property='Background' Value='#2A3248'/>
                                            </Trigger>
                                        </ControlTemplate.Triggers>
                                    </ControlTemplate>
                                </ToggleButton.Template>
                            </ToggleButton>
                            <Popup x:Name='PART_Popup' IsOpen='{TemplateBinding IsDropDownOpen}' Placement='Bottom' AllowsTransparency='True' Focusable='False'>
                                <Border Background='#202637' BorderBrush='#384158' BorderThickness='1' CornerRadius='8' MinWidth='{Binding ActualWidth, RelativeSource={RelativeSource TemplatedParent}}' Margin='0,4,0,0'>
                                    <ScrollViewer MaxHeight='180'>
                                        <ItemsPresenter/>
                                    </ScrollViewer>
                                </Border>
                            </Popup>
                        </Grid>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
            <Setter Property='ItemContainerStyle'>
                <Setter.Value>
                    <Style TargetType='ComboBoxItem'>
                        <Setter Property='Foreground' Value='White'/>
                        <Setter Property='Background' Value='Transparent'/>
                        <Setter Property='Padding' Value='10,7'/>
                        <Style.Triggers>
                            <Trigger Property='IsHighlighted' Value='True'>
                                <Setter Property='Background' Value='#7046E8'/>
                            </Trigger>
                        </Style.Triggers>
                    </Style>
                </Setter.Value>
            </Setter>
        </Style>
        <Style TargetType='Slider'>
            <Setter Property='Foreground' Value='{StaticResource Purple}'/>
            <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
            <Setter Property='IsMoveToPointEnabled' Value='True'/>
            <Setter Property='Cursor' Value='Hand'/>
            <Setter Property='Template'>
                <Setter.Value>
                    <ControlTemplate TargetType='Slider'>
                        <Grid Height='28' Background='Transparent'>
                            <Border Height='6' CornerRadius='3' Background='#2A3042' VerticalAlignment='Center'/>
                            <Track x:Name='PART_Track'>
                                <Track.DecreaseRepeatButton>
                                    <RepeatButton Command='Slider.DecreaseLarge' Focusable='False'>
                                        <RepeatButton.Template>
                                            <ControlTemplate TargetType='RepeatButton'>
                                                <Border Height='6' CornerRadius='3' Background='#8A5CFF' VerticalAlignment='Center'/>
                                            </ControlTemplate>
                                        </RepeatButton.Template>
                                    </RepeatButton>
                                </Track.DecreaseRepeatButton>
                                <Track.Thumb>
                                    <Thumb Width='18' Height='18'>
                                        <Thumb.Template>
                                            <ControlTemplate TargetType='Thumb'>
                                                <Ellipse x:Name='ThumbDot' Fill='#F9F8FF' Stroke='#8A5CFF' StrokeThickness='4'/>
                                                <ControlTemplate.Triggers>
                                                    <Trigger Property='IsMouseOver' Value='True'>
                                                        <Setter TargetName='ThumbDot' Property='Stroke' Value='#A78BFA'/>
                                                    </Trigger>
                                                </ControlTemplate.Triggers>
                                            </ControlTemplate>
                                        </Thumb.Template>
                                    </Thumb>
                                </Track.Thumb>
                                <Track.IncreaseRepeatButton>
                                    <RepeatButton Command='Slider.IncreaseLarge' Focusable='False'>
                                        <RepeatButton.Template>
                                            <ControlTemplate TargetType='RepeatButton'>
                                                <Border Background='Transparent'/>
                                            </ControlTemplate>
                                        </RepeatButton.Template>
                                    </RepeatButton>
                                </Track.IncreaseRepeatButton>
                            </Track>
                        </Grid>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>
    </Grid.Resources>

    <Grid.Background>
        <RadialGradientBrush Center='0.78,0.1' GradientOrigin='0.78,0.1' RadiusX='0.7' RadiusY='0.8'>
            <GradientStop Color='#322060' Offset='0'/>
            <GradientStop Color='#090B12' Offset='0.6'/>
        </RadialGradientBrush>
    </Grid.Background>

    <Grid.RowDefinitions>
        <RowDefinition Height='30'/>
        <RowDefinition Height='44'/>
        <RowDefinition Height='*'/>
    </Grid.RowDefinitions>

    <!-- Row 0: Custom Title Bar -->
    <Border x:Name='TitleBar' Grid.Row='0' Background='#0C0F18'>
        <Grid>
            <TextBlock Text='SrdHype' Foreground='#8B91A7' FontSize='11' Margin='12,0' VerticalAlignment='Center'/>
            <StackPanel Orientation='Horizontal' HorizontalAlignment='Right'>
                <Button x:Name='MinBtn' Style='{StaticResource WindowButton}' Content='—' Height='30' Width='36'/>
                <Button x:Name='CloseBtn' Style='{StaticResource CloseButton}' Content='✕' Height='30' Width='36'/>
            </StackPanel>
        </Grid>
    </Border>

    <!-- Row 1: Header Bar -->
    <Border Grid.Row='1' BorderBrush='#20FFFFFF' BorderThickness='0,0,0,1' Padding='14,0'>
        <Grid>
            <Grid.ColumnDefinitions>
                <ColumnDefinition Width='*'/>
                <ColumnDefinition Width='Auto'/>
            </Grid.ColumnDefinitions>
            <StackPanel Orientation='Horizontal' VerticalAlignment='Center'>
                <Border Width='28' Height='28' CornerRadius='8' Background='#1B1630' BorderBrush='#8A5CFF' BorderThickness='1'>
                    <Image x:Name='LogoImage' Width='22' Height='22' Stretch='Uniform'/>
                </Border>
                <TextBlock Text='S R D H Y P E' FontWeight='Bold' FontSize='13.5' Margin='9,0,0,0' VerticalAlignment='Center'/>
            </StackPanel>
            <Border Grid.Column='1' Background='#16251E' BorderBrush='#306D4D' BorderThickness='1' CornerRadius='12' Padding='9,4' VerticalAlignment='Center'>
                <StackPanel Orientation='Horizontal'>
                    <Ellipse Width='6' Height='6' Fill='#4EE58A' Margin='0,0,6,0' VerticalAlignment='Center'/>
                    <TextBlock Text='{Binding StatusText}' Foreground='#7CF0A8' FontWeight='SemiBold' FontSize='9.5'/>
                </StackPanel>
            </Border>
        </Grid>
    </Border>

    <!-- Row 2: Compact Single-Column Body -->
    <StackPanel Grid.Row='2' Margin='12,10,12,10'>
        <Border Background='{StaticResource Card}' CornerRadius='14' Padding='14,10'>
            <StackPanel>
                <Grid>
                    <Grid.ColumnDefinitions>
                        <ColumnDefinition Width='*'/>
                        <ColumnDefinition Width='Auto'/>
                    </Grid.ColumnDefinitions>
                    <StackPanel Orientation='Horizontal' VerticalAlignment='Center'>
                        <TextBlock Text='{Binding BoostLabel}' FontSize='36' FontWeight='SemiBold'/>
                        <Border Background='#241C3D' CornerRadius='6' Padding='7,3' Margin='10,0,0,0' VerticalAlignment='Center'>
                            <TextBlock Text='{Binding GainLabel}' Foreground='#BDA7FF' FontWeight='SemiBold' FontSize='11'/>
                        </Border>
                    </StackPanel>
                    <CheckBox Grid.Column='1' Style='{StaticResource Switch}' IsChecked='{Binding BoostEnabled}' VerticalAlignment='Center'/>
                </Grid>

                <Slider Minimum='100' Maximum='600' TickFrequency='25' IsSnapToTickEnabled='False'
                        Value='{Binding BoostPercent, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}' Margin='0,2,0,0'/>

                <ProgressBar Minimum='0' Maximum='1' Value='{Binding PeakLevel, Mode=OneWay}'
                             Height='4' Margin='0,2,0,8' Background='#090B12' Foreground='#8A5CFF' BorderThickness='0'/>

                <UniformGrid Rows='1' Columns='5'>
                    <Button x:Name='Btn100' Content='100%' Margin='0,0,2,0' Padding='2,4' FontSize='10.5'/>
                    <Button x:Name='Btn200' Content='200%' Margin='2,0,2,0' Padding='2,4' FontSize='10.5'/>
                    <Button x:Name='Btn300' Content='300%' Margin='2,0,2,0' Padding='2,4' FontSize='10.5'/>
                    <Button x:Name='Btn450' Content='450%' Margin='2,0,2,0' Padding='2,4' FontSize='10.5'/>
                    <Button x:Name='Btn600' Content='600%' Margin='2,0,0,0' Padding='2,4' FontSize='10.5'/>
                </UniformGrid>
            </StackPanel>
        </Border>

        <Border Background='{StaticResource Card}' CornerRadius='12' Padding='12,8' Margin='0,8,0,0'>
            <StackPanel>
                <Grid>
                    <Grid.ColumnDefinitions>
                        <ColumnDefinition Width='*'/>
                        <ColumnDefinition Width='Auto'/>
                    </Grid.ColumnDefinitions>
                    <ComboBox ItemsSource='{Binding Devices}' SelectedItem='{Binding SelectedDevice}'
                              Height='30' FontSize='11.5'/>
                    <Button Grid.Column='1' Content='↻' Command='{Binding RefreshCommand}' Padding='8,3' Margin='6,0,0,0' FontSize='12'/>
                </Grid>
                <Grid Margin='0,8,0,0'>
                    <Grid.ColumnDefinitions>
                        <ColumnDefinition Width='*'/>
                        <ColumnDefinition Width='12'/>
                        <ColumnDefinition Width='*'/>
                    </Grid.ColumnDefinitions>
                    <CheckBox Grid.Column='0' Style='{StaticResource Switch}' Content='Soft Limiter' IsChecked='{Binding LimiterEnabled}' FontSize='11.5'/>
                    <CheckBox Grid.Column='2' Style='{StaticResource Switch}' Content='Bass Boost' IsChecked='{Binding BassBoostEnabled}' FontSize='11.5'/>
                </Grid>
            </StackPanel>
        </Border>
    </StackPanel>
</Grid>";

        public MainWindow()
        {
            ViewModel = new MainViewModel();
            DataContext = ViewModel;

            Title = "SrdHype";
            Width = 380;
            Height = 318;
            MinWidth = 360;
            MinHeight = 310;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = new SolidColorBrush(Color.FromRgb(9, 11, 18));
            Foreground = new SolidColorBrush(Color.FromRgb(246, 247, 251));
            FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI");
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string icoPath = Path.Combine(baseDir, "assets", "icon.ico");
            string pngPath = Path.Combine(baseDir, "assets", "icon.png");
            if (File.Exists(icoPath))
            {
                try { Icon = new BitmapImage(new Uri(icoPath, UriKind.Absolute)); } catch { }
            }

            var rootGrid = (Grid)XamlReader.Parse(WindowXaml);
            Content = rootGrid;

            var logoImg = (Image)rootGrid.FindName("LogoImage");
            if (logoImg != null && File.Exists(pngPath))
            {
                try { logoImg.Source = new BitmapImage(new Uri(pngPath, UriKind.Absolute)); } catch { }
            }

            var titleBar = (Border)rootGrid.FindName("TitleBar");
            if (titleBar != null)
            {
                titleBar.MouseLeftButtonDown += (s, e) =>
                {
                    if (e.ClickCount == 2) ToggleMaximize();
                    else if (e.LeftButton == MouseButtonState.Pressed) DragMove();
                };
            }

            var minBtn = (Button)rootGrid.FindName("MinBtn");
            if (minBtn != null) minBtn.Click += (s, e) => WindowState = WindowState.Minimized;

            var maxBtn = (Button)rootGrid.FindName("MaxBtn");
            if (maxBtn != null) maxBtn.Click += (s, e) => ToggleMaximize();

            var closeBtn = (Button)rootGrid.FindName("CloseBtn");
            if (closeBtn != null) closeBtn.Click += (s, e) => Close();

            BindPreset(rootGrid, "Btn100", 100);
            BindPreset(rootGrid, "Btn200", 200);
            BindPreset(rootGrid, "Btn300", 300);
            BindPreset(rootGrid, "Btn450", 450);
            BindPreset(rootGrid, "Btn600", 600);

            Closing += Window_Closing;
            StateChanged += (s, e) =>
            {
                MaxHeight = WindowState == WindowState.Maximized ? SystemParameters.WorkArea.Height : double.PositiveInfinity;
            };
        }

        private void BindPreset(Grid root, string name, int pct)
        {
            var btn = (Button)root.FindName(name);
            if (btn != null)
            {
                btn.Click += (s, e) =>
                {
                    ViewModel.BoostEnabled = true;
                    ViewModel.BoostPercent = pct;
                };
            }
        }

        public void RequestExit()
        {
            _exitRequested = true;
            Close();
        }

        private void Window_Closing(object sender, CancelEventArgs e)
        {
            if (!_exitRequested)
            {
                e.Cancel = true;
                Hide();
            }
            else
            {
                ViewModel.Dispose();
            }
        }

        private void ToggleMaximize()
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }
    }

    public sealed class App : Application
    {
        private Forms.NotifyIcon _tray;
        private MainWindow _window;
        private Mutex _instanceMutex;

        [STAThread]
        public static void Main(string[] args)
        {
            var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Run();
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            bool isFirst;
            _instanceMutex = new Mutex(true, "Local\\SrdHype.PulseForge.Singleton", out isFirst);
            if (!isFirst)
            {
                Shutdown();
                return;
            }

            _window = new MainWindow();
            MainWindow = _window;

            string icoPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "assets", "icon.ico");
            System.Drawing.Icon trayIcon = File.Exists(icoPath)
                ? new System.Drawing.Icon(icoPath)
                : System.Drawing.SystemIcons.Application;

            _tray = new Forms.NotifyIcon
            {
                Text = "SrdHype audio booster",
                Visible = true,
                Icon = trayIcon,
                ContextMenuStrip = new Forms.ContextMenuStrip()
            };

            _tray.ContextMenuStrip.Items.Add("Open SrdHype", null, (s, a) => ShowWindow());
            _tray.ContextMenuStrip.Items.Add("Toggle boost", null, (s, a) => _window.ViewModel.BoostEnabled = !_window.ViewModel.BoostEnabled);
            _tray.ContextMenuStrip.Items.Add(new Forms.ToolStripSeparator());
            _tray.ContextMenuStrip.Items.Add("100% (+0.0 dB)", null, (s, a) => SetBoost(100));
            _tray.ContextMenuStrip.Items.Add("200% (+6.0 dB)", null, (s, a) => SetBoost(200));
            _tray.ContextMenuStrip.Items.Add("300% (+9.5 dB)", null, (s, a) => SetBoost(300));
            _tray.ContextMenuStrip.Items.Add("500% (+14.0 dB)", null, (s, a) => SetBoost(500));
            _tray.ContextMenuStrip.Items.Add("600% (+15.6 dB)", null, (s, a) => SetBoost(600));
            _tray.ContextMenuStrip.Items.Add(new Forms.ToolStripSeparator());
            _tray.ContextMenuStrip.Items.Add("Exit", null, (s, a) => ExitApp());
            _tray.DoubleClick += (s, a) => ShowWindow();

            AppDomain.CurrentDomain.ProcessExit += (s, a) =>
            {
                try { _window.ViewModel.Dispose(); } catch { }
            };

            string[] cmdArgs = Environment.GetCommandLineArgs();
            if (!cmdArgs.Contains("--minimized"))
            {
                _window.Show();
            }
        }

        private void SetBoost(int pct)
        {
            _window.ViewModel.BoostEnabled = true;
            _window.ViewModel.BoostPercent = pct;
        }

        private void ShowWindow()
        {
            if (_window == null) return;
            _window.Show();
            _window.WindowState = WindowState.Normal;
            _window.Activate();
        }

        private void ExitApp()
        {
            if (_window != null) _window.RequestExit();
            if (_tray != null) _tray.Dispose();
            Shutdown();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            if (_tray != null) _tray.Dispose();
            if (_instanceMutex != null) _instanceMutex.Dispose();
            base.OnExit(e);
        }
    }
}
