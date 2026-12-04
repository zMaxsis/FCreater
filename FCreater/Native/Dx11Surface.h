#pragma once
#include <d2d1_1.h>
#include <d3d11.h>
#include <dxgi.h>
#include <wrl/client.h>

class Dx11Surface {
    Microsoft::WRL::ComPtr<IDXGISwapChain> swap;
    Microsoft::WRL::ComPtr<ID3D11DeviceContext> immediate;
    Microsoft::WRL::ComPtr<ID2D1DeviceContext> context;
    Microsoft::WRL::ComPtr<ID2D1Bitmap1> bitmap;
    unsigned width = 0, height = 0;

    bool Bind(unsigned w, unsigned h) {
        Microsoft::WRL::ComPtr<IDXGISurface> surface;
        const auto properties = D2D1::BitmapProperties1(
            D2D1_BITMAP_OPTIONS_TARGET | D2D1_BITMAP_OPTIONS_CANNOT_DRAW,
            D2D1::PixelFormat(DXGI_FORMAT_B8G8R8A8_UNORM, D2D1_ALPHA_MODE_IGNORE), 96, 96);
        if (FAILED(swap->GetBuffer(0, IID_PPV_ARGS(&surface))) ||
            FAILED(context->CreateBitmapFromDxgiSurface(surface.Get(), &properties, &bitmap))) return false;
        width = w;
        height = h;
        return true;
    }

public:
    bool Open(HWND window, unsigned w, unsigned h, D3D_FEATURE_LEVEL level) {
        using Microsoft::WRL::ComPtr;
        ComPtr<ID3D11Device> device;
        ComPtr<IDXGIDevice> source;
        ComPtr<IDXGIAdapter> adapter;
        ComPtr<IDXGIFactory> factory;
        ComPtr<ID2D1Factory1> d2dFactory;
        ComPtr<ID2D1Device> d2dDevice;
        if (FAILED(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT,
            &level, 1, D3D11_SDK_VERSION, &device, nullptr, &immediate)) ||
            FAILED(device.As(&source)) ||
            FAILED(source->GetAdapter(&adapter)) ||
            FAILED(adapter->GetParent(IID_PPV_ARGS(&factory))) ||
            FAILED(D2D1CreateFactory(D2D1_FACTORY_TYPE_SINGLE_THREADED, d2dFactory.GetAddressOf())) ||
            FAILED(d2dFactory->CreateDevice(source.Get(), &d2dDevice)) ||
            FAILED(d2dDevice->CreateDeviceContext(D2D1_DEVICE_CONTEXT_OPTIONS_NONE, &context))) return false;
        DXGI_SWAP_CHAIN_DESC desc{};
        desc.BufferDesc.Width = w;
        desc.BufferDesc.Height = h;
        desc.BufferDesc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
        desc.SampleDesc.Count = 1;
        desc.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
        desc.BufferCount = 1;
        desc.OutputWindow = window;
        desc.Windowed = TRUE;
        desc.SwapEffect = DXGI_SWAP_EFFECT_DISCARD;
        if (FAILED(factory->CreateSwapChain(device.Get(), &desc, &swap))) return false;
        factory->MakeWindowAssociation(window, DXGI_MWA_NO_ALT_ENTER);
        context->SetUnitMode(D2D1_UNIT_MODE_PIXELS);
        return Bind(w, h);
    }

    ID2D1DeviceContext* Target() const { return context.Get(); }

    bool Begin(unsigned w, unsigned h) {
        if (w != width || h != height) {
            context->SetTarget(nullptr);
            bitmap.Reset();
            immediate->ClearState();
            immediate->Flush();
            if (FAILED(swap->ResizeBuffers(1, w, h, DXGI_FORMAT_B8G8R8A8_UNORM, 0)) ||
                !Bind(w, h)) return false;
        }
        context->SetTarget(bitmap.Get());
        return true;
    }

    HRESULT Present() {
        context->SetTarget(nullptr);
        return swap->Present(1, DXGI_PRESENT_DO_NOT_WAIT);
    }
};
