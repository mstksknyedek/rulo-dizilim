#include <windows.h>
#include <stdio.h>
#include "mock_h.h"

struct Doc : IMockDoc
{
    LONG refs = 1; ITypeInfo* info = nullptr;
    STDMETHODIMP QueryInterface(REFIID iid, void** out)
    {
        if (iid == IID_IUnknown || iid == IID_IDispatch || iid == IID_IMockBase || iid == IID_IMockDoc) { *out = this; AddRef(); return S_OK; }
        *out = nullptr; return E_NOINTERFACE;
    }
    STDMETHODIMP_(ULONG) AddRef() { return InterlockedIncrement(&refs); }
    STDMETHODIMP_(ULONG) Release() { ULONG n = InterlockedDecrement(&refs); if (!n) delete this; return n; }
    STDMETHODIMP GetTypeInfoCount(UINT* n) { *n = 1; return S_OK; }
    STDMETHODIMP GetTypeInfo(UINT, LCID, ITypeInfo** out) { info->AddRef(); *out = info; return S_OK; }
    STDMETHODIMP GetIDsOfNames(REFIID, LPOLESTR* names, UINT n, LCID, DISPID* ids) { return DispGetIDsOfNames(info, names, n, ids); }
    STDMETHODIMP Invoke(DISPID id, REFIID, LCID, WORD flags, DISPPARAMS* p, VARIANT* r, EXCEPINFO* e, UINT* a) { return DispInvoke(static_cast<IMockDoc*>(this), info, id, flags, p, r, e, a); }

    STDMETHODIMP GetBoundingBox(double* x, double* y, double* w, double* h, VARIANT_BOOL outline)
    { *x = 1.5; *y = -2.25; *w = outline ? 72.5 : 70.5; *h = 40; return S_OK; }
    STDMETHODIMP ExportBitmap(BSTR f, long filter, MockRange range, long type, long w, long h, long dpi, VARIANT_BOOL profile, MockCompression c, IMockRect* pal, IMockRect* area, BSTR* r)
    {
        wchar_t t[400];
        swprintf_s(t, L"%s|%ld|%d|%ld|%ld|%ld|%ld|%d|%d|%s|%s", f, filter, range, type, w, h, dpi, profile, c, pal ? L"dolu" : L"bos", area ? L"dolu" : L"bos");
        *r = SysAllocString(t); return S_OK;
    }
    STDMETHODIMP Strict(BSTR f, IMockRect* pal, BSTR* r) { *r = SysAllocString(pal ? L"dolu" : L"bos"); return S_OK; }
};

extern "C" __declspec(dllexport) HRESULT __stdcall CreateMock(LPCWSTR tlb, IDispatch** out)
{
    ITypeLib* lib; HRESULT hr = LoadTypeLibEx(tlb, REGKIND_NONE, &lib);
    if (FAILED(hr)) return hr;
    Doc* d = new Doc();
    hr = lib->GetTypeInfoOfGuid(IID_IMockDoc, &d->info);
    lib->Release();
    if (FAILED(hr)) { delete d; return hr; }
    *out = d; return S_OK;
}
