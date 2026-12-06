#![no_std]
#![allow(non_snake_case, non_camel_case_types, dead_code)]

use core::ffi::c_void;
use core::panic::PanicInfo;

#[panic_handler]
fn panic(_info: &PanicInfo) -> ! {
    loop {}
}

#[no_mangle]
pub static _fltused: i32 = 0;

type HRESULT = i32;
type ULONG = u32;
type DWORD = u32;
type UINT32 = u32;
type UINT = u32;
type BOOL = i32;
type HANDLE = *mut c_void;
type LPVOID = *mut c_void;
type LPCWSTR = *const u16;
type HNSTIME = i64;

const S_OK: HRESULT = 0;
const S_FALSE: HRESULT = 1;
const E_POINTER: HRESULT = -2147467261; // 0x80004003
const E_NOINTERFACE: HRESULT = -2147467262; // 0x80004002
const E_OUTOFMEMORY: HRESULT = -2147024882; // 0x8007000E
const E_INVALIDARG: HRESULT = -2147024809; // 0x80070057
const CLASS_E_NOAGGREGATION: HRESULT = -2147221232; // 0x80040110
const CLASS_E_CLASSNOTAVAILABLE: HRESULT = -2147221231; // 0x80040111

const GENERIC_READ: DWORD = 0x80000000;
const FILE_SHARE_READ: DWORD = 0x00000001;
const FILE_SHARE_WRITE: DWORD = 0x00000002;
const OPEN_EXISTING: DWORD = 3;
const FILE_ATTRIBUTE_NORMAL: DWORD = 0x00000080;
const PAGE_READONLY: DWORD = 0x02;
const FILE_MAP_READ: DWORD = 0x0004;
const INVALID_HANDLE_VALUE: HANDLE = (-1isize) as HANDLE;

const BUFFER_INVALID: UINT32 = 0;
const BUFFER_VALID: UINT32 = 1;
const BUFFER_SILENT: UINT32 = 2;
const CONTROL_MAGIC: i32 = 0x50464231; // "PFB1"

#[repr(C)]
#[derive(Copy, Clone, PartialEq, Eq)]
pub struct GUID {
    pub data1: u32,
    pub data2: u16,
    pub data3: u16,
    pub data4: [u8; 8],
}

// {E8B67A26-51D9-49F8-9B60-2C5C3A928C23}
const CLSID_SRDHYPE_APO: GUID = GUID {
    data1: 0xE8B67A26, data2: 0x51D9, data3: 0x49F8,
    data4: [0x9B, 0x60, 0x2C, 0x5C, 0x3A, 0x92, 0x8C, 0x23],
};

// {DD2A17AF-6774-4389-91D7-EA65AC120A69}
const IID_ISRDHYPE_APO: GUID = GUID {
    data1: 0xDD2A17AF, data2: 0x6774, data3: 0x4389,
    data4: [0x91, 0xD7, 0xEA, 0x65, 0xAC, 0x12, 0x0A, 0x69],
};

// {7D7B4AC7-BA83-4DF4-91D1-4D0BF697F4B9}
const SRDHYPE_EFFECT_ID: GUID = GUID {
    data1: 0x7D7B4AC7, data2: 0xBA83, data3: 0x4DF4,
    data4: [0x91, 0xD1, 0x4D, 0x0B, 0xF6, 0x97, 0xF4, 0xB9],
};

const IID_IUNKNOWN: GUID = GUID {
    data1: 0x00000000, data2: 0x0000, data3: 0x0000,
    data4: [0xC0, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x46],
};

const IID_ICLASSFACTORY: GUID = GUID {
    data1: 0x00000001, data2: 0x0000, data3: 0x0000,
    data4: [0xC0, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x46],
};

// {9E1D6A6D-DDBC-4E95-A4C7-AD64BA37846C}
const IID_IAUDIOPROCESSINGOBJECTRT: GUID = GUID {
    data1: 0x9E1D6A6D, data2: 0xDDBC, data3: 0x4E95,
    data4: [0xA4, 0xC7, 0xAD, 0x64, 0xBA, 0x37, 0x84, 0x6C],
};

#[repr(C)]
pub struct APO_CONNECTION_PROPERTY {
    pub pBuffer: usize,
    pub u32ValidFrameCount: UINT32,
    pub u32BufferFlags: UINT32,
    pub u32Signature: UINT32,
}

#[repr(C)]
pub struct ControlBlock {
    pub magic: i32,
    pub version: i32,
    pub enabled: i32,
    pub gain: f32,
    pub limiter: i32,
}

#[link(name = "kernel32")]
extern "system" {
    fn CreateFileW(
        lpFileName: LPCWSTR,
        dwDesiredAccess: DWORD,
        dwShareMode: DWORD,
        lpSecurityAttributes: LPVOID,
        dwCreationDisposition: DWORD,
        dwFlagsAndAttributes: DWORD,
        hTemplateFile: HANDLE,
    ) -> HANDLE;
    fn CreateFileMappingW(
        hFile: HANDLE,
        lpFileMappingAttributes: LPVOID,
        flProtect: DWORD,
        dwMaximumSizeHigh: DWORD,
        dwMaximumSizeLow: DWORD,
        lpName: LPCWSTR,
    ) -> HANDLE;
    fn MapViewOfFile(
        hFileMappingObject: HANDLE,
        dwDesiredAccess: DWORD,
        dwFileOffsetHigh: DWORD,
        dwFileOffsetLow: DWORD,
        dwNumberOfBytesToMap: usize,
    ) -> LPVOID;
    fn UnmapViewOfFile(lpBaseAddress: LPVOID) -> BOOL;
    fn CloseHandle(hObject: HANDLE) -> BOOL;
}

#[inline(always)]
fn fast_exp_neg(x: f32) -> f32 {
    // Pade rational approximation for exp(-x) for x >= 0
    if x > 10.0 {
        return 0.0;
    }
    let x2 = x * x;
    let num = 1.0 - 0.5 * x + 0.1 * x2;
    let den = 1.0 + 0.5 * x + 0.1 * x2 + 0.016 * x2 * x;
    let r = num / den;
    if r < 0.0 { 0.0 } else { r }
}

#[no_mangle]
pub unsafe extern "system" fn SrdHype_ProcessBuffer(
    source: *const f32,
    dest: *mut f32,
    samples: UINT32,
    enabled: BOOL,
    gain: f32,
    limiter: BOOL,
) {
    if source.is_null() || dest.is_null() {
        return;
    }
    let g = if gain < 0.0 { 0.0 } else if gain > 6.0 { 6.0 } else { gain };
    let is_en = enabled != 0;
    let is_lim = limiter != 0;
    for i in 0..(samples as usize) {
        let mut val = *source.add(i);
        if is_en {
            val *= g;
            let abs_v = if val < 0.0 { -val } else { val };
            if is_lim && abs_v > 0.90 {
                let sign = if val < 0.0 { -1.0 } else { 1.0 };
                let ex = (abs_v - 0.90) * 2.0;
                val = sign * (0.90 + 0.10 * (1.0 - fast_exp_neg(ex)));
            }
        }
        *dest.add(i) = val;
    }
}

#[no_mangle]
pub extern "system" fn DllMain(_hinst: LPVOID, _reason: DWORD, _reserved: LPVOID) -> BOOL {
    1
}

#[no_mangle]
pub extern "system" fn DllCanUnloadNow() -> HRESULT {
    S_FALSE
}

#[no_mangle]
pub unsafe extern "system" fn DllGetClassObject(
    _rclsid: *const GUID,
    _riid: *const GUID,
    ppv: *mut LPVOID,
) -> HRESULT {
    if !ppv.is_null() {
        *ppv = core::ptr::null_mut();
    }
    CLASS_E_CLASSNOTAVAILABLE
}
