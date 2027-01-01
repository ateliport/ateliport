use std::ffi::{CStr, c_void};
use std::ptr::null_mut;

use windows::Win32::Graphics::Direct3D11::{ID3D11Device, ID3D11Texture2D};
use windows::Win32::System::LibraryLoader::{
    GetProcAddress, LOAD_LIBRARY_SEARCH_SYSTEM32, LoadLibraryExW,
};
use windows::core::{Interface, s, w};

use crate::sys::*;

const API_VERSION: u32 = NVENCAPI_MAJOR_VERSION | (NVENCAPI_MINOR_VERSION << 24);

/// `NVENCAPI_STRUCT_VERSION`. 머리 파일의 매크로라 생성되지 않아 옮겨 적었다.
const fn version(v: u32) -> u32 {
    API_VERSION | (v << 16) | (0x7 << 28)
}
const EXT: u32 = 1 << 31;

const FUNCTION_LIST_VER: u32 = version(2);
const OPEN_SESSION_VER: u32 = version(1);
const CONFIG_VER: u32 = version(8) | EXT;
const PRESET_CONFIG_VER: u32 = version(4) | EXT;
const INITIALIZE_VER: u32 = version(6) | EXT;
const REGISTER_VER: u32 = version(4);
const BITSTREAM_VER: u32 = version(1);
const MAP_VER: u32 = version(4);
const PIC_VER: u32 = version(6) | EXT;
const LOCK_VER: u32 = version(1) | EXT;

const fn guid(a: u32, b: u16, c: u16, d: [u8; 8]) -> GUID {
    GUID {
        Data1: a,
        Data2: b,
        Data3: c,
        Data4: d,
    }
}
const CODEC_AV1: GUID = guid(
    0x0a352289,
    0x0aa7,
    0x4759,
    [0x86, 0x2d, 0x5d, 0x15, 0xcd, 0x16, 0xd2, 0x54],
);
const PRESET_P1: GUID = guid(
    0xfc0a8d3e,
    0x45f8,
    0x4cf8,
    [0x80, 0xc7, 0x29, 0x88, 0x71, 0x59, 0x0e, 0xbf],
);
const PRESET_P4: GUID = guid(
    0x90a7b826,
    0xdf06,
    0x4862,
    [0xb9, 0xd2, 0xcd, 0x6d, 0x73, 0xa0, 0x86, 0x81],
);

fn same(a: &GUID, b: &GUID) -> bool {
    (a.Data1, a.Data2, a.Data3, a.Data4) == (b.Data1, b.Data2, b.Data3, b.Data4)
}

type GetMaxVersion = unsafe extern "system" fn(*mut u32) -> NVENCSTATUS;
type CreateInstance = unsafe extern "system" fn(*mut NV_ENCODE_API_FUNCTION_LIST) -> NVENCSTATUS;

/// 불러온 NVENC 함수 표.
pub struct Nvenc {
    f: Box<NV_ENCODE_API_FUNCTION_LIST>,
    /// 드라이버가 지원하는 API 버전 (주, 부).
    pub driver_api: (u32, u32),
}

impl Nvenc {
    pub fn load() -> Result<Self, String> {
        // SAFETY: System32에서만 찾는다.
        let dll =
            unsafe { LoadLibraryExW(w!("nvEncodeAPI64.dll"), None, LOAD_LIBRARY_SEARCH_SYSTEM32) }
                .map_err(|_| "NVENC 없음: nvEncodeAPI64.dll이 없음(NVIDIA 드라이버 없음)")?;
        // SAFETY: 아래 두 함수의 형식은 nvEncodeAPI.h의 선언과 같다.
        let (get_max, create) = unsafe {
            let get_max = GetProcAddress(dll, s!("NvEncodeAPIGetMaxSupportedVersion"))
                .ok_or("NvEncodeAPIGetMaxSupportedVersion 없음")?;
            let create = GetProcAddress(dll, s!("NvEncodeAPICreateInstance"))
                .ok_or("NvEncodeAPICreateInstance 없음")?;
            (
                std::mem::transmute::<unsafe extern "system" fn() -> isize, GetMaxVersion>(get_max),
                std::mem::transmute::<unsafe extern "system" fn() -> isize, CreateInstance>(create),
            )
        };
        let mut max = 0;
        // SAFETY: 출력 변수는 살아 있다.
        let status = unsafe { get_max(&mut max) };
        let driver_api = (max >> 4, max & 0xf);
        if status != NV_ENC_SUCCESS || driver_api < (NVENCAPI_MAJOR_VERSION, NVENCAPI_MINOR_VERSION)
        {
            return Err(format!(
                "드라이버가 오래됨: NVENC API {}.{}, 필요 {NVENCAPI_MAJOR_VERSION}.{NVENCAPI_MINOR_VERSION}",
                driver_api.0, driver_api.1
            ));
        }
        // SAFETY: 함수 표는 0으로 채워도 되는 C 구조체다.
        let mut f: Box<NV_ENCODE_API_FUNCTION_LIST> = Box::new(unsafe { std::mem::zeroed() });
        f.version = FUNCTION_LIST_VER;
        // SAFETY: version을 채운 구조체를 넘긴다.
        let status = unsafe { create(&mut *f) };
        if status != NV_ENC_SUCCESS {
            return Err(format!("NVENC 함수 표를 받지 못함: {status}"));
        }
        Ok(Self { f, driver_api })
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Preset {
    /// 가장 빠름.
    P1,
    /// 화질과 속도의 중간.
    P4,
}

#[derive(Clone, Copy, Debug)]
pub struct Settings {
    pub width: u32,
    pub height: u32,
    pub fps: u32,
    pub bitrate: u32,
    /// 버퍼 크기를 프레임 몇 장 분량으로 둘지. 작을수록 지연이 작고 화질 변동이 크다.
    pub vbv_frames: u32,
    pub preset: Preset,
}

pub struct Frame {
    pub data: Vec<u8>,
    pub average_qp: u32,
}

/// 텍스처 하나를 AV1로 압축하는 세션. 장치를 만든 스레드에서만 쓴다.
pub struct Encoder<'a> {
    api: &'a Nvenc,
    session: *mut c_void,
    registered: NV_ENC_REGISTERED_PTR,
    bitstream: NV_ENC_OUTPUT_PTR,
    settings: Settings,
    frame: u32,
    // 등록해 둔 동안 살아 있어야 한다.
    _texture: ID3D11Texture2D,
    _device: ID3D11Device,
}

macro_rules! call {
    ($self:ident, $name:ident ( $($arg:expr),* )) => {{
        let f = $self.api.f.$name.ok_or(concat!(stringify!($name), " 없음"))?;
        // SAFETY: 인자는 호출하는 쪽에서 버전을 채운 살아 있는 구조체다.
        let status = unsafe { f($($arg),*) };
        $self.check(status, stringify!($name))
    }};
}

impl<'a> Encoder<'a> {
    pub fn new(
        api: &'a Nvenc,
        device: &ID3D11Device,
        texture: &ID3D11Texture2D,
        settings: Settings,
    ) -> Result<Self, String> {
        let mut this = Encoder {
            api,
            session: null_mut(),
            registered: null_mut(),
            bitstream: null_mut(),
            settings,
            frame: 0,
            _texture: texture.clone(),
            _device: device.clone(),
        };
        // SAFETY: 0으로 채워도 되는 C 구조체다(아래도 같다).
        let mut open: NV_ENC_OPEN_ENCODE_SESSION_EX_PARAMS = unsafe { std::mem::zeroed() };
        open.version = OPEN_SESSION_VER;
        open.deviceType = NV_ENC_DEVICE_TYPE_DIRECTX;
        open.device = device.as_raw();
        open.apiVersion = API_VERSION;
        let mut session = null_mut();
        let opened = call!(this, nvEncOpenEncodeSessionEx(&mut open, &mut session));
        // 실패해도 세션 값이 생기면 Drop에서 닫아야 한다.
        this.session = session;
        opened?;
        this.require_av1()?;
        this.initialize()?;

        let mut register: NV_ENC_REGISTER_RESOURCE = unsafe { std::mem::zeroed() };
        register.version = REGISTER_VER;
        register.resourceType = NV_ENC_INPUT_RESOURCE_TYPE_DIRECTX;
        register.width = settings.width;
        register.height = settings.height;
        register.resourceToRegister = texture.as_raw();
        register.bufferFormat = NV_ENC_BUFFER_FORMAT_ARGB;
        register.bufferUsage = NV_ENC_INPUT_IMAGE;
        call!(this, nvEncRegisterResource(this.session, &mut register))?;
        this.registered = register.registeredResource;

        let mut create: NV_ENC_CREATE_BITSTREAM_BUFFER = unsafe { std::mem::zeroed() };
        create.version = BITSTREAM_VER;
        call!(this, nvEncCreateBitstreamBuffer(this.session, &mut create))?;
        this.bitstream = create.bitstreamBuffer;
        Ok(this)
    }

    fn check(&self, status: NVENCSTATUS, what: &str) -> Result<(), String> {
        if status == NV_ENC_SUCCESS {
            return Ok(());
        }
        let mut detail = String::new();
        if let (Some(f), false) = (self.api.f.nvEncGetLastErrorString, self.session.is_null()) {
            // SAFETY: 세션이 살아 있고, 돌려주는 문자열은 0으로 끝난다.
            let text = unsafe { f(self.session) };
            if !text.is_null() {
                detail = unsafe { CStr::from_ptr(text) }
                    .to_string_lossy()
                    .into_owned();
            }
        }
        Err(format!("{what} 실패: 상태 {status} {detail}"))
    }

    fn require_av1(&self) -> Result<(), String> {
        let mut count = 0;
        call!(self, nvEncGetEncodeGUIDCount(self.session, &mut count))?;
        let mut guids = vec![guid(0, 0, 0, [0; 8]); count as usize];
        let mut got = 0;
        call!(
            self,
            nvEncGetEncodeGUIDs(self.session, guids.as_mut_ptr(), count, &mut got)
        )?;
        if guids.iter().take(got as usize).any(|g| same(g, &CODEC_AV1)) {
            Ok(())
        } else {
            Err("이 그래픽카드는 AV1 압축을 지원하지 않음".into())
        }
    }

    fn initialize(&mut self) -> Result<(), String> {
        let s = self.settings;
        let preset_guid = match s.preset {
            Preset::P1 => PRESET_P1,
            Preset::P4 => PRESET_P4,
        };
        let mut preset: Box<NV_ENC_PRESET_CONFIG> = Box::new(unsafe { std::mem::zeroed() });
        preset.version = PRESET_CONFIG_VER;
        preset.presetCfg.version = CONFIG_VER;
        call!(
            self,
            nvEncGetEncodePresetConfigEx(
                self.session,
                CODEC_AV1,
                preset_guid,
                NV_ENC_TUNING_INFO_ULTRA_LOW_LATENCY,
                &mut *preset
            )
        )?;

        let config = &mut preset.presetCfg;
        config.version = CONFIG_VER;
        // 키 프레임은 처음 한 번, 뒤 프레임 참조 없음.
        config.gopLength = NVENC_INFINITE_GOPLENGTH;
        config.frameIntervalP = 1;
        let rc = &mut config.rcParams;
        rc.rateControlMode = NV_ENC_PARAMS_RC_CBR;
        rc.averageBitRate = s.bitrate;
        rc.maxBitRate = s.bitrate;
        rc.vbvBufferSize = (s.bitrate / s.fps).saturating_mul(s.vbv_frames);
        rc.vbvInitialDelay = rc.vbvBufferSize;
        rc.multiPass = NV_ENC_TWO_PASS_QUARTER_RESOLUTION;
        rc.set_enableAQ(1);
        rc.set_zeroReorderDelay(1);
        // SAFETY: 코덱이 AV1이므로 공용체의 av1Config를 쓴다.
        unsafe {
            let av1 = &mut config.encodeCodecConfig.av1Config;
            av1.idrPeriod = NVENC_INFINITE_GOPLENGTH;
            av1.set_repeatSeqHdr(1);
            av1.set_outputAnnexBFormat(0);
        }

        let mut init: NV_ENC_INITIALIZE_PARAMS = unsafe { std::mem::zeroed() };
        init.version = INITIALIZE_VER;
        init.encodeGUID = CODEC_AV1;
        init.presetGUID = preset_guid;
        init.tuningInfo = NV_ENC_TUNING_INFO_ULTRA_LOW_LATENCY;
        init.encodeWidth = s.width;
        init.encodeHeight = s.height;
        init.darWidth = s.width;
        init.darHeight = s.height;
        init.frameRateNum = s.fps;
        init.frameRateDen = 1;
        init.enablePTD = 1;
        init.encodeConfig = config;
        call!(self, nvEncInitializeEncoder(self.session, &mut init))
    }

    /// 등록한 텍스처의 지금 내용을 압축한다. 끝날 때까지 기다린다.
    pub fn encode(&mut self) -> Result<Frame, String> {
        let mut map: NV_ENC_MAP_INPUT_RESOURCE = unsafe { std::mem::zeroed() };
        map.version = MAP_VER;
        map.registeredResource = self.registered;
        call!(self, nvEncMapInputResource(self.session, &mut map))?;
        let frame = self.encode_mapped(map.mappedResource, map.mappedBufferFmt);
        let unmapped = call!(
            self,
            nvEncUnmapInputResource(self.session, map.mappedResource)
        );
        let frame = frame?;
        unmapped?;
        Ok(frame)
    }

    fn encode_mapped(
        &mut self,
        input: NV_ENC_INPUT_PTR,
        format: NV_ENC_BUFFER_FORMAT,
    ) -> Result<Frame, String> {
        let mut pic: Box<NV_ENC_PIC_PARAMS> = Box::new(unsafe { std::mem::zeroed() });
        pic.version = PIC_VER;
        pic.inputWidth = self.settings.width;
        pic.inputHeight = self.settings.height;
        pic.inputPitch = self.settings.width;
        pic.inputBuffer = input;
        pic.bufferFmt = format;
        pic.outputBitstream = self.bitstream;
        pic.pictureStruct = NV_ENC_PIC_STRUCT_FRAME;
        pic.frameIdx = self.frame;
        pic.inputTimeStamp = u64::from(self.frame);
        self.frame += 1;
        call!(self, nvEncEncodePicture(self.session, &mut *pic))?;

        let mut lock: Box<NV_ENC_LOCK_BITSTREAM> = Box::new(unsafe { std::mem::zeroed() });
        lock.version = LOCK_VER;
        lock.outputBitstream = self.bitstream;
        call!(self, nvEncLockBitstream(self.session, &mut *lock))?;
        // SAFETY: 잠근 동안 이 범위를 읽을 수 있다.
        let data = unsafe {
            std::slice::from_raw_parts(
                lock.bitstreamBufferPtr.cast::<u8>(),
                lock.bitstreamSizeInBytes as usize,
            )
        }
        .to_vec();
        let average_qp = lock.frameAvgQP;
        call!(self, nvEncUnlockBitstream(self.session, self.bitstream))?;
        Ok(Frame { data, average_qp })
    }
}

impl Drop for Encoder<'_> {
    fn drop(&mut self) {
        if self.session.is_null() {
            return;
        }
        let f = &self.api.f;
        // SAFETY: 만든 것만, 만든 순서의 반대로 닫는다.
        unsafe {
            if let (Some(destroy), false) =
                (f.nvEncDestroyBitstreamBuffer, self.bitstream.is_null())
            {
                destroy(self.session, self.bitstream);
            }
            if let (Some(unregister), false) =
                (f.nvEncUnregisterResource, self.registered.is_null())
            {
                unregister(self.session, self.registered);
            }
            if let Some(destroy) = f.nvEncDestroyEncoder {
                destroy(self.session);
            }
        }
    }
}
