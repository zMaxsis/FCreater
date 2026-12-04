#pragma once
#include <d2d1_1.h>
#include <d3d12.h>
#include <d3d11on12.h>
#include <dxgi1_4.h>
#include <wrl/client.h>

class Dx12Surface {
    using Bitmap = Microsoft::WRL::ComPtr<ID2D1Bitmap1>;
    using Resource = Microsoft::WRL::ComPtr<ID3D11Resource>;
    Microsoft::WRL::ComPtr<IDXGISwapChain3> swap;
    Microsoft::WRL::ComPtr<ID3D12Device> device;
    Microsoft::WRL::ComPtr<ID3D12CommandQueue> queue;
    Microsoft::WRL::ComPtr<ID3D11On12Device> bridge;
    Microsoft::WRL::ComPtr<ID3D11DeviceContext> immediate;
    Microsoft::WRL::ComPtr<ID2D1DeviceContext> context;
    Resource wrapped[2];
    Bitmap bitmap[2];
    unsigned width = 0, height = 0, active = 0;
    bool acquired = false;

    void ClearBuffers() {
        if (context) context->SetTarget(nullptr);
        for (auto& item : bitmap) item.Reset();
        for (auto& item : wrapped) item.Reset();
        if (immediate) { immediate->ClearState(); immediate->Flush(); }
    }

    bool Resize(unsigned w, unsigned h) {
        ClearBuffers();
        if (FAILED(swap->ResizeBuffers(2, w, h, DXGI_FORMAT_B8G8R8A8_UNORM, 0))) return false;
        const D3D11_RESOURCE_FLAGS flags{D3D11_BIND_RENDER_TARGET};
        const D2D1_BITMAP_PROPERTIES1 properties = D2D1::BitmapProperties1(
            D2D1_BITMAP_OPTIONS_TARGET | D2D1_BITMAP_OPTIONS_CANNOT_DRAW,
            D2D1::PixelFormat(DXGI_FORMAT_B8G8R8A8_UNORM, D2D1_ALPHA_MODE_IGNORE), 96, 96);
        for (unsigned i = 0; i < 2; i++) {
            Microsoft::WRL::ComPtr<ID3D12Resource> buffer;
            Microsoft::WRL::ComPtr<IDXGISurface> surface;
            if (FAILED(swap->GetBuffer(i, IID_PPV_ARGS(&buffer))) ||
                FAILED(bridge->CreateWrappedResource(buffer.Get(), &flags, D3D12_RESOURCE_STATE_RENDER_TARGET,
                    D3D12_RESOURCE_STATE_PRESENT, IID_PPV_ARGS(&wrapped[i]))) ||
                FAILED(wrapped[i].As(&surface)) ||
                FAILED(context->CreateBitmapFromDxgiSurface(surface.Get(), &properties, &bitmap[i]))) return false;
        }
        width = w;
        height = h;
        return true;
    }

public:
    ~Dx12Surface() {
        if (acquired) {
            auto resource = wrapped[active].Get();
            bridge->ReleaseWrappedResources(&resource, 1);
        }
        ClearBuffers();
    }

    bool Open(HWND window, unsigned w, unsigned h) {
        using Microsoft::WRL::ComPtr;
        ComPtr<IDXGIFactory4> factory;
        ComPtr<IDXGISwapChain1> chain;
        ComPtr<ID3D11Device> d3d11;
        ComPtr<IDXGIDevice> dxgiDevice;
        ComPtr<ID2D1Factory1> d2dFactory;
        ComPtr<ID2D1Device> d2dDevice;
        if (FAILED(CreateDXGIFactory1(IID_PPV_ARGS(&factory))) ||
            FAILED(D3D12CreateDevice(nullptr, D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&device)))) return false;
        D3D12_COMMAND_QUEUE_DESC queueSpec{};
        if (FAILED(device->CreateCommandQueue(&queueSpec, IID_PPV_ARGS(&queue)))) return false;
        IUnknown* queues[]{queue.Get()};
        if (FAILED(D3D11On12CreateDevice(device.Get(), D3D11_CREATE_DEVICE_BGRA_SUPPORT, nullptr, 0,
            queues, 1, 0, &d3d11, &immediate, nullptr)) ||
            FAILED(d3d11.As(&bridge)) || FAILED(d3d11.As(&dxgiDevice))) return false;
        DXGI_SWAP_CHAIN_DESC1 desc{};
        desc.Width = w; desc.Height = h; desc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
        desc.SampleDesc.Count = 1; desc.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
        desc.BufferCount = 2; desc.SwapEffect = DXGI_SWAP_EFFECT_FLIP_DISCARD;
        desc.Scaling = DXGI_SCALING_STRETCH; desc.AlphaMode = DXGI_ALPHA_MODE_IGNORE;
        if (FAILED(factory->CreateSwapChainForHwnd(queue.Get(), window, &desc, nullptr, nullptr, &chain)) ||
            FAILED(chain.As(&swap)) ||
            FAILED(D2D1CreateFactory(D2D1_FACTORY_TYPE_SINGLE_THREADED, d2dFactory.GetAddressOf())) ||
            FAILED(d2dFactory->CreateDevice(dxgiDevice.Get(), &d2dDevice)) ||
            FAILED(d2dDevice->CreateDeviceContext(D2D1_DEVICE_CONTEXT_OPTIONS_NONE, &context))) return false;
        context->SetUnitMode(D2D1_UNIT_MODE_PIXELS);
        return Resize(w,h);
    }

    ID2D1DeviceContext* Target() const { return context.Get(); }
    bool Begin(unsigned w, unsigned h) {
        if ((width != w || height != h) && !Resize(w,h)) return false;
        active = swap->GetCurrentBackBufferIndex();
        auto resource = wrapped[active].Get();
        bridge->AcquireWrappedResources(&resource, 1);
        acquired = true;
        context->SetTarget(bitmap[active].Get());
        return true;
    }

    HRESULT Present() {
        context->SetTarget(nullptr);
        auto resource = wrapped[active].Get();
        bridge->ReleaseWrappedResources(&resource, 1);
        acquired = false;
        immediate->Flush();
        return swap->Present(1, DXGI_PRESENT_DO_NOT_WAIT);
    }
};
