//! 확인용 코드(2번): 가상 모니터의 화면을 D3D11 텍스처로 받을 수 있는가.
//!
//! Desktop Duplication(DXGI)으로 받는다. 화면 배치는 읽기만 하고 바꾸지 않는다.
//! 본 제작의 캡처가 아니다.
#![cfg(windows)]

use windows::Win32::Foundation::HMODULE;
use windows::Win32::Graphics::Direct3D::D3D_DRIVER_TYPE_UNKNOWN;
use windows::Win32::Graphics::Direct3D11::{
    D3D11_BIND_RENDER_TARGET, D3D11_BIND_SHADER_RESOURCE, D3D11_CPU_ACCESS_READ,
    D3D11_CREATE_DEVICE_BGRA_SUPPORT, D3D11_MAP_READ, D3D11_MAPPED_SUBRESOURCE, D3D11_SDK_VERSION,
    D3D11_TEXTURE2D_DESC, D3D11_USAGE_DEFAULT, D3D11_USAGE_STAGING, D3D11CreateDevice,
    ID3D11Device, ID3D11DeviceContext, ID3D11Texture2D,
};
use windows::Win32::Graphics::Dxgi::Common::{DXGI_FORMAT_B8G8R8A8_UNORM, DXGI_SAMPLE_DESC};
use windows::Win32::Graphics::Dxgi::{
    CreateDXGIFactory1, DXGI_ERROR_ACCESS_LOST, DXGI_ERROR_WAIT_TIMEOUT, DXGI_OUTDUPL_FRAME_INFO,
    IDXGIAdapter1, IDXGIFactory1, IDXGIOutput1, IDXGIOutputDuplication,
};
use windows::Win32::Graphics::Gdi::{DISPLAY_DEVICEW, EnumDisplayDevicesW};
use windows::core::{Interface, PCWSTR};

/// NVIDIA의 PCI 제조사 번호.
pub const VENDOR_NVIDIA: u32 = 0x10DE;
/// Virtual Display Driver가 만드는 모니터의 EDID 제조사·제품 표시.
const VIRTUAL_MARK: &str = "MTT1337";
/// `EnumDisplayDevicesW`에 장치 경로를 달라고 하는 플래그.
const EDD_GET_DEVICE_INTERFACE_NAME: u32 = 1;

pub struct Adapter {
    pub name: String,
    pub vendor: u32,
    pub adapter: IDXGIAdapter1,
    pub outputs: Vec<Output>,
}

#[derive(Clone)]
pub struct Output {
    /// `\\.\DISPLAY1` 같은 이름.
    pub device_name: String,
    pub is_virtual: bool,
    pub left: i32,
    pub top: i32,
    pub width: u32,
    pub height: u32,
    pub output: IDXGIOutput1,
}

fn wide_to_string(w: &[u16]) -> String {
    let end = w.iter().position(|&c| c == 0).unwrap_or(w.len());
    String::from_utf16_lossy(&w[..end])
}

fn monitor_path(device_name: &[u16]) -> String {
    let mut dd = DISPLAY_DEVICEW {
        cb: size_of::<DISPLAY_DEVICEW>() as u32,
        ..Default::default()
    };
    // SAFETY: device_name은 0으로 끝나고 dd는 cb를 채운 지역 변수다.
    let ok = unsafe {
        EnumDisplayDevicesW(
            PCWSTR(device_name.as_ptr()),
            0,
            &mut dd,
            EDD_GET_DEVICE_INTERFACE_NAME,
        )
    };
    if ok.as_bool() {
        wide_to_string(&dd.DeviceID)
    } else {
        String::new()
    }
}

/// 그래픽카드와 거기에 붙은 화면. 가상 모니터는 Windows가 고른 그래픽카드 아래에 나타난다.
pub fn adapters() -> Result<Vec<Adapter>, String> {
    // SAFETY: 인자가 없는 COM 생성 함수다.
    let factory: IDXGIFactory1 =
        unsafe { CreateDXGIFactory1() }.map_err(|e| format!("DXGI를 열지 못함: {e}"))?;
    let mut list = Vec::new();
    // SAFETY: 범위를 벗어나면 오류를 돌려주므로 거기서 멈춘다.
    while let Ok(adapter) = unsafe { factory.EnumAdapters1(list.len() as u32) } {
        // SAFETY: 살아 있는 COM 객체의 조회다.
        let desc = unsafe { adapter.GetDesc1() }.map_err(|e| e.to_string())?;
        let mut outputs = Vec::new();
        let mut index = 0;
        // SAFETY: 위와 같다.
        while let Ok(output) = unsafe { adapter.EnumOutputs(index) } {
            index += 1;
            // SAFETY: 위와 같다.
            let d = unsafe { output.GetDesc() }.map_err(|e| e.to_string())?;
            if !d.AttachedToDesktop.as_bool() {
                continue;
            }
            let r = d.DesktopCoordinates;
            outputs.push(Output {
                device_name: wide_to_string(&d.DeviceName),
                is_virtual: monitor_path(&d.DeviceName).contains(VIRTUAL_MARK),
                left: r.left,
                top: r.top,
                width: (r.right - r.left) as u32,
                height: (r.bottom - r.top) as u32,
                output: output.cast().map_err(|e| e.to_string())?,
            });
        }
        list.push(Adapter {
            name: wide_to_string(&desc.Description),
            vendor: desc.VendorId,
            adapter,
            outputs,
        });
    }
    Ok(list)
}

/// 한 그래픽카드의 D3D11 장치. 한 스레드에서만 쓴다.
#[derive(Clone)]
pub struct Gpu {
    pub device: ID3D11Device,
    pub context: ID3D11DeviceContext,
}

impl Gpu {
    pub fn new(adapter: &IDXGIAdapter1) -> Result<Self, String> {
        let mut device = None;
        let mut context = None;
        // SAFETY: 출력 변수는 살아 있는 지역 변수다.
        unsafe {
            D3D11CreateDevice(
                adapter,
                D3D_DRIVER_TYPE_UNKNOWN,
                HMODULE::default(),
                D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                None,
                D3D11_SDK_VERSION,
                Some(&mut device),
                None,
                Some(&mut context),
            )
        }
        .map_err(|e| format!("D3D11 장치를 만들지 못함: {e}"))?;
        Ok(Self {
            device: device.ok_or("D3D11 장치 없음")?,
            context: context.ok_or("D3D11 문맥 없음")?,
        })
    }

    fn create(&self, width: u32, height: u32, staging: bool) -> Result<ID3D11Texture2D, String> {
        let desc = D3D11_TEXTURE2D_DESC {
            Width: width,
            Height: height,
            MipLevels: 1,
            ArraySize: 1,
            Format: DXGI_FORMAT_B8G8R8A8_UNORM,
            SampleDesc: DXGI_SAMPLE_DESC {
                Count: 1,
                Quality: 0,
            },
            Usage: if staging {
                D3D11_USAGE_STAGING
            } else {
                D3D11_USAGE_DEFAULT
            },
            BindFlags: if staging {
                0
            } else {
                (D3D11_BIND_RENDER_TARGET.0 | D3D11_BIND_SHADER_RESOURCE.0) as u32
            },
            CPUAccessFlags: if staging {
                D3D11_CPU_ACCESS_READ.0 as u32
            } else {
                0
            },
            MiscFlags: 0,
        };
        let mut texture = None;
        // SAFETY: desc는 살아 있고 초기 데이터는 없다.
        unsafe { self.device.CreateTexture2D(&desc, None, Some(&mut texture)) }
            .map_err(|e| format!("텍스처를 만들지 못함: {e}"))?;
        texture.ok_or_else(|| "텍스처 없음".into())
    }

    /// 압축기에 넘길 수 있는 BGRA 텍스처.
    pub fn texture(&self, width: u32, height: u32) -> Result<ID3D11Texture2D, String> {
        self.create(width, height, false)
    }

    /// CPU 메모리의 BGRA 화면을 텍스처에 올린다.
    pub fn upload(&self, texture: &ID3D11Texture2D, width: u32, pixels: &[u8]) {
        let mut desc = D3D11_TEXTURE2D_DESC::default();
        // SAFETY: desc는 살아 있는 지역 변수다.
        unsafe { texture.GetDesc(&mut desc) };
        assert!(desc.Width == width);
        assert!(pixels.len() >= width as usize * desc.Height as usize * 4);
        // SAFETY: 위에서 길이를 확인했다.
        unsafe {
            self.context
                .UpdateSubresource(texture, 0, None, pixels.as_ptr().cast(), width * 4, 0)
        };
    }
}

/// 텍스처를 CPU로 읽어 오는 통로.
pub struct Readback {
    gpu: Gpu,
    staging: ID3D11Texture2D,
    pub width: u32,
    pub height: u32,
    pixels: Vec<u8>,
}

impl Readback {
    pub fn new(gpu: &Gpu, width: u32, height: u32) -> Result<Self, String> {
        Ok(Self {
            gpu: gpu.clone(),
            staging: gpu.create(width, height, true)?,
            width,
            height,
            pixels: vec![0; width as usize * height as usize * 4],
        })
    }

    pub fn read(&mut self, source: &ID3D11Texture2D) -> Result<&[u8], String> {
        let row = self.width as usize * 4;
        let mut mapped = D3D11_MAPPED_SUBRESOURCE::default();
        // SAFETY: staging은 source와 크기·형식이 같고, Map이 성공한 동안만 포인터를 읽는다.
        unsafe {
            self.gpu.context.CopyResource(&self.staging, source);
            self.gpu
                .context
                .Map(&self.staging, 0, D3D11_MAP_READ, 0, Some(&mut mapped))
                .map_err(|e| format!("화면을 읽지 못함: {e}"))?;
            for y in 0..self.height as usize {
                let src = mapped.pData.cast::<u8>().add(y * mapped.RowPitch as usize);
                std::ptr::copy_nonoverlapping(src, self.pixels[y * row..].as_mut_ptr(), row);
            }
            self.gpu.context.Unmap(&self.staging, 0);
        }
        Ok(&self.pixels)
    }
}

/// 화면 하나를 받는다. 새 화면은 `texture`에 복사한다.
pub struct Duplicator {
    gpu: Gpu,
    duplication: IDXGIOutputDuplication,
    pub texture: ID3D11Texture2D,
    pub width: u32,
    pub height: u32,
}

impl Duplicator {
    /// `gpu`는 `output`이 붙은 그래픽카드의 장치여야 한다.
    pub fn new(gpu: &Gpu, output: &Output) -> Result<Self, String> {
        // SAFETY: 살아 있는 COM 객체를 넘긴다.
        let duplication = unsafe { output.output.DuplicateOutput(&gpu.device) }
            .map_err(|e| format!("화면 복제를 시작하지 못함: {e}"))?;
        Ok(Self {
            gpu: gpu.clone(),
            duplication,
            texture: gpu.texture(output.width, output.height)?,
            width: output.width,
            height: output.height,
        })
    }

    /// 새 화면이 오면 `Some(화면에 표시된 QPC 시각)`. 마우스만 움직였거나 변화가 없으면 `None`.
    pub fn next(&mut self, timeout_ms: u32) -> Result<Option<i64>, String> {
        let mut info = DXGI_OUTDUPL_FRAME_INFO::default();
        let mut resource = None;
        // SAFETY: 출력 변수는 살아 있는 지역 변수다.
        match unsafe {
            self.duplication
                .AcquireNextFrame(timeout_ms, &mut info, &mut resource)
        } {
            Ok(()) => {}
            Err(e) if e.code() == DXGI_ERROR_WAIT_TIMEOUT => return Ok(None),
            Err(e) if e.code() == DXGI_ERROR_ACCESS_LOST => {
                return Err("화면 복제가 끊김(배치나 화면 모드가 바뀜)".into());
            }
            Err(e) => return Err(format!("화면을 받지 못함: {e}")),
        }
        let result = (|| {
            if info.LastPresentTime == 0 {
                return Ok(None);
            }
            let frame: ID3D11Texture2D = resource
                .ok_or("화면 자원 없음")?
                .cast()
                .map_err(|e| e.to_string())?;
            // SAFETY: 두 텍스처는 크기와 형식이 같다.
            unsafe { self.gpu.context.CopyResource(&self.texture, &frame) };
            Ok(Some(info.LastPresentTime))
        })();
        // SAFETY: 위에서 AcquireNextFrame이 성공했다.
        unsafe { self.duplication.ReleaseFrame() }.map_err(|e| e.to_string())?;
        result
    }
}
