#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <d2d1.h>
#include <new>
#include <memory>
#include "Dx12Surface.h"
#include "Dx11Surface.h"

namespace {
template<class T> void release(T*& resource) {
    if (resource) resource->Release();
    resource = nullptr;
}

struct Renderer {
    ID2D1Factory* factory = nullptr;
    ID2D1RenderTarget* target = nullptr;
    ID2D1HwndRenderTarget* hwndTarget = nullptr;
    std::unique_ptr<Dx12Surface> dx12;
    std::unique_ptr<Dx11Surface> dx11;
    ID2D1SolidColorBrush* white = nullptr;
    bool drawing = false;
    int backend = 1;
    ~Renderer() { release(white); release(target); release(factory); }
};
}

#define EXPORT extern "C" __declspec(dllexport)

EXPORT Renderer* fc_gpu_create_mode(HWND window, int preferred) {
    RECT rect{};
    if (!GetClientRect(window, &rect) || rect.right <= 0 || rect.bottom <= 0) return nullptr;
    auto engine = new(std::nothrow) Renderer();
    if (!engine) return nullptr;
    HRESULT hr = D2D1CreateFactory(D2D1_FACTORY_TYPE_SINGLE_THREADED, &engine->factory);
    if (SUCCEEDED(hr) && preferred >= 12) {
        engine->dx12.reset(new(std::nothrow) Dx12Surface());
        if (engine->dx12 && engine->dx12->Open(window, rect.right, rect.bottom)) {
            engine->target = engine->dx12->Target();
            engine->target->AddRef();
            engine->backend = 12;
            return engine;
        }
        engine->dx12.reset();
    }
    if (SUCCEEDED(hr)) {
        for (int version = 11; version >= 10; --version) {
            if (preferred < version) continue;
            engine->dx11.reset(new(std::nothrow) Dx11Surface());
            const auto level = version == 11 ? D3D_FEATURE_LEVEL_11_0 : D3D_FEATURE_LEVEL_10_0;
            if (engine->dx11 && engine->dx11->Open(window, rect.right, rect.bottom, level)) {
                engine->target = engine->dx11->Target();
                engine->target->AddRef();
                engine->backend = version;
                return engine;
            }
            engine->dx11.reset();
        }
    }
    if (SUCCEEDED(hr)) {
        const auto properties = D2D1::RenderTargetProperties(D2D1_RENDER_TARGET_TYPE_HARDWARE,
            D2D1::PixelFormat(DXGI_FORMAT_B8G8R8A8_UNORM, D2D1_ALPHA_MODE_IGNORE), 96, 96);
        const auto target = D2D1::HwndRenderTargetProperties(window, D2D1::SizeU(rect.right, rect.bottom));
        hr = engine->factory->CreateHwndRenderTarget(properties, target, &engine->hwndTarget);
        if (SUCCEEDED(hr)) engine->target = engine->hwndTarget;
    }
    if (FAILED(hr)) { delete engine; return nullptr; }
    return engine;
}

EXPORT Renderer* fc_gpu_create(HWND window) { return fc_gpu_create_mode(window, 12); }
EXPORT void fc_gpu_destroy(Renderer* engine) { delete engine; }
EXPORT unsigned fc_gpu_max_texture(Renderer* engine) { return engine->target->GetMaximumBitmapSize(); }
EXPORT int fc_gpu_backend(Renderer* engine) { return engine->backend; }

EXPORT ID2D1Bitmap* fc_gpu_upload(Renderer* engine, int width, int height, const void* pixels, unsigned stride) {
    ID2D1Bitmap* image = nullptr;
    const auto properties = D2D1::BitmapProperties(
        D2D1::PixelFormat(DXGI_FORMAT_B8G8R8A8_UNORM, D2D1_ALPHA_MODE_PREMULTIPLIED), 96, 96);
    if (FAILED(engine->target->CreateBitmap(D2D1::SizeU(width, height), pixels, stride, properties, &image))) return nullptr;
    return image;
}

EXPORT void fc_gpu_release_image(ID2D1Bitmap* image) { release(image); }

EXPORT int fc_gpu_begin(Renderer* engine, unsigned width, unsigned height, unsigned rgb) {
    if (engine->dx12) {
        if (!engine->dx12->Begin(width, height)) return 0;
    } else if (engine->dx11) {
        if (!engine->dx11->Begin(width, height)) return 0;
    } else {
        const auto previous = engine->target->GetPixelSize();
        if ((previous.width != width || previous.height != height) &&
            FAILED(engine->hwndTarget->Resize(D2D1::SizeU(width, height)))) return 0;
    }
    engine->target->BeginDraw();
    engine->drawing = true;
    engine->target->Clear(D2D1::ColorF(rgb));
    return 1;
}

EXPORT void fc_gpu_draw(Renderer* engine, ID2D1Bitmap* image, float x, float y, float width, float height, float opacity,
    int nearest, float clipX, float clipY, float clipWidth, float clipHeight, float radius) {
    const auto clip = D2D1::RectF(clipX, clipY, clipX + clipWidth, clipY + clipHeight);
    const auto size = engine->target->GetPixelSize();
    const bool clipping = radius > 0 || clipX > 0 || clipY > 0 || clip.right < size.width || clip.bottom < size.height;
    ID2D1RoundedRectangleGeometry* mask = nullptr;
    bool rounded = radius > 0 && SUCCEEDED(engine->factory->CreateRoundedRectangleGeometry(
        D2D1::RoundedRect(clip, radius, radius), &mask));
    if (rounded) {
        engine->target->PushLayer(D2D1::LayerParameters(clip, mask), nullptr);
    } else if (clipping) engine->target->PushAxisAlignedClip(clip, D2D1_ANTIALIAS_MODE_ALIASED);
    engine->target->DrawBitmap(image, D2D1::RectF(x, y, x + width, y + height), opacity,
        nearest ? D2D1_BITMAP_INTERPOLATION_MODE_NEAREST_NEIGHBOR : D2D1_BITMAP_INTERPOLATION_MODE_LINEAR);
    if (rounded) engine->target->PopLayer();
    else if (clipping) engine->target->PopAxisAlignedClip();
    release(mask);
}

EXPORT int fc_gpu_end(Renderer* engine) {
    if (!engine->drawing) return 0;
    engine->drawing = false;
    const bool success = SUCCEEDED(engine->target->EndDraw());
    const HRESULT present = engine->dx12 ? engine->dx12->Present() :
        engine->dx11 ? engine->dx11->Present() : S_OK;
    if (!success) return 0;
    if (present == DXGI_ERROR_WAS_STILL_DRAWING || present == DXGI_STATUS_OCCLUDED) return 2;
    return SUCCEEDED(present) ? 1 : 0;
}

EXPORT void fc_gpu_neon(Renderer* engine, int width, int height, float pulse) {
    if (!engine->white && FAILED(engine->target->CreateSolidColorBrush(D2D1::ColorF(D2D1::ColorF::White), &engine->white))) return;
    const auto outline = D2D1::RoundedRect(D2D1::RectF(8, 8, float(width - 8), float(height - 8)), 18, 18);
    for (int glow = 14; glow >= 2; glow -= 2) {
        engine->white->SetOpacity((14 + (14 - glow) * 2) * (0.65f + pulse * 0.55f) / 255.0f);
        engine->target->DrawRoundedRectangle(outline, engine->white, float(glow));
    }
    engine->white->SetOpacity((176 + pulse * 79) / 255.0f);
    engine->target->DrawRoundedRectangle(outline, engine->white, 1.6f);
}
