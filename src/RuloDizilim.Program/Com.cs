using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;
// .NET Framework aynı adların eskilerini de taşır.
using TYPEATTR = System.Runtime.InteropServices.ComTypes.TYPEATTR;
using TYPEDESC = System.Runtime.InteropServices.ComTypes.TYPEDESC;
using FUNCDESC = System.Runtime.InteropServices.ComTypes.FUNCDESC;
using ELEMDESC = System.Runtime.InteropServices.ComTypes.ELEMDESC;
using VARDESC = System.Runtime.InteropServices.ComTypes.VARDESC;
using PARAMFLAG = System.Runtime.InteropServices.ComTypes.PARAMFLAG;
using INVOKEKIND = System.Runtime.InteropServices.ComTypes.INVOKEKIND;
using TYPEKIND = System.Runtime.InteropServices.ComTypes.TYPEKIND;

namespace RuloDizilim.Program;

/// <summary>
/// Geç bağlamalı COM çağrıları. Corel'in birlikte çalışma kitaplığı dağıtılmaz ve sürüme bağlı kalınmaz;
/// "dynamic" bu nesne modelinde bazı üyeleri bağlayamadığı için InvokeMember kullanılır.
/// </summary>
[SupportedOSPlatform("windows")]
public static class Com
{
    public static object? Call(object o, string name, params object?[] args) =>
        Invoke(o, name, BindingFlags.InvokeMethod | BindingFlags.GetProperty, args, null);

    public static object Get(object o, string name, params object?[] args) =>
        Call(o, name, args) ?? throw new InvalidOperationException(name + " boş döndü.");

    public static T Get<T>(object o, string name, params object?[] args) =>
        (T)Convert.ChangeType(Get(o, name, args), typeof(T), CultureInfo.InvariantCulture);

    // SetProperty, "Let" ile "Set"i birlikte gönderir ve bazı nesneler bunu reddeder; VBA gibi yalnızca "Let" gönderilir.
    public static void Set(object o, string name, object value) => Invoke(o, name, BindingFlags.PutDispProperty, new[] { value }, null);

    /// <summary>İlk <paramref name="outs"/> parametresi çağrılan tarafça doldurulur (VBA'daki ByRef).</summary>
    public static void CallOut(object o, string name, int outs, object?[] args)
    {
        var mod = new ParameterModifier(args.Length);
        for (int i = 0; i < outs; i++) mod[i] = true;
        Invoke(o, name, BindingFlags.InvokeMethod, args, new[] { mod });
    }

    public sealed record Param(string Name, string Type, bool IsObject, bool HasDefault, object? Default);

    /// <summary>
    /// Verilmeyen isteğe bağlı parametreleri tür kitaplığındaki varsayılanlarla doldurup çağırır. VBA bunu kendisi yapar;
    /// dışarıdan yapılan çağrıda eksik bırakılan nesne parametresi "tür uyuşmazlığı" hatası verir.
    /// </summary>
    /// <param name="objects">Nesne parametresi için değer; null dönerse "Nothing" gönderilir.</param>
    public static object? CallFull(object o, string name, object?[] given, Func<string, object?>? objects = null)
    {
        var all = Signature(o, name) ?? throw new InvalidOperationException(name + ": parametre listesi okunamadı.");
        if (all.Count < given.Length) throw new InvalidOperationException($"{name}: {all.Count} parametre var, {given.Length} verildi.");
        return Call(o, name, given.Concat(all.Skip(given.Length).Select(p =>
            p.IsObject ? objects?.Invoke(p.Name) ?? new DispatchWrapper(null) : p.HasDefault ? p.Default : Type.Missing)).ToArray());
    }

    public static string Describe(object o, string name) => name + "(" + (Signature(o, name) is { } all
        ? string.Join(", ", all.Select(p => $"{p.Name}:{p.Type}{(p.HasDefault ? "=" + (p.Default ?? "boş") : "")}")) : "okunamadı") + ")";

    /// <summary>Metodun parametreleri; nesne tür bilgisi vermiyorsa null.</summary>
    public static List<Param>? Signature(object o, string method)
    {
        try { ((IDispatchInfo)o).GetTypeInfo(0, 0, out ITypeInfo info); return Find(info, method); }
        catch (Exception e) when (e is COMException or InvalidCastException or NotImplementedException) { return null; }
    }

    private static TYPEATTR Attributes(ITypeInfo t)
    {
        t.GetTypeAttr(out IntPtr p);
        try { return Marshal.PtrToStructure<TYPEATTR>(p); } finally { t.ReleaseTypeAttr(p); }
    }

    private static List<Param>? Find(ITypeInfo t, string method)
    {
        var attr = Attributes(t);
        for (int f = 0; f < attr.cFuncs; f++)
        {
            t.GetFuncDesc(f, out IntPtr pf);
            try
            {
                var d = Marshal.PtrToStructure<FUNCDESC>(pf);
                var names = new string[64];
                t.GetNames(d.memid, names, names.Length, out int got);
                if (d.invkind != INVOKEKIND.INVOKE_FUNC || got == 0 || !names[0].Equals(method, StringComparison.OrdinalIgnoreCase)) continue;
                var list = new List<Param>();
                for (int i = 0; i < d.cParams; i++)
                {
                    var e = Marshal.PtrToStructure<ELEMDESC>(d.lprgelemdescParam + i * Marshal.SizeOf<ELEMDESC>());
                    var flags = e.desc.paramdesc.wParamFlags;
                    if ((flags & (PARAMFLAG.PARAMFLAG_FRETVAL | PARAMFLAG.PARAMFLAG_FLCID)) != 0) continue;
                    bool has = (flags & PARAMFLAG.PARAMFLAG_FHASDEFAULT) != 0 && e.desc.paramdesc.lpVarValue != IntPtr.Zero;
                    // PARAMDESCEX: 4 bayt uzunluk, 8 bayta hizalı VARIANT
                    object? value = has ? Marshal.GetObjectForNativeVariant(e.desc.paramdesc.lpVarValue + 8) : null;
                    var (type, isObject) = Kind(t, e.tdesc);
                    list.Add(new Param(i + 1 < got ? names[i + 1] : "p" + i, type, isObject, has, value));
                }
                return list;
            }
            finally { t.ReleaseFuncDesc(pf); }
        }
        for (int i = 0; i < attr.cImplTypes; i++)
        {
            t.GetRefTypeOfImplType(i, out int href);
            t.GetRefTypeInfo(href, out ITypeInfo b);
            if (Find(b, method) is { } found) return found;
        }
        return null;
    }

    private static (string, bool) Kind(ITypeInfo t, TYPEDESC d)
    {
        switch ((VarEnum)d.vt)
        {
            case VarEnum.VT_DISPATCH or VarEnum.VT_UNKNOWN: return ("nesne", true);
            case VarEnum.VT_PTR:
                var (inner, isObject) = Kind(t, Marshal.PtrToStructure<TYPEDESC>(d.lpValue));
                return (isObject ? inner : inner + "*", isObject);
            case VarEnum.VT_USERDEFINED:
                t.GetRefTypeInfo(unchecked((int)d.lpValue.ToInt64()), out ITypeInfo r);
                r.GetDocumentation(-1, out string name, out _, out _, out _);
                var a = Attributes(r);
                return a.typekind == TYPEKIND.TKIND_ALIAS ? Kind(r, a.tdescAlias)
                    : (name, a.typekind is TYPEKIND.TKIND_DISPATCH or TYPEKIND.TKIND_INTERFACE or TYPEKIND.TKIND_COCLASS);
            default: return (((VarEnum)d.vt).ToString()[3..].ToLowerInvariant(), false);
        }
    }

    private static object? Invoke(object o, string name, BindingFlags kind, object?[] args, ParameterModifier[]? mods)
    {
        try { return o.GetType().InvokeMember(name, kind, null, o, args, mods, CultureInfo.InvariantCulture, null); }
        catch (TargetInvocationException e) when (e.InnerException != null)
        { throw new InvalidOperationException($"{name}: {e.InnerException.Message}", e.InnerException); }
        catch (COMException e) { throw new InvalidOperationException($"{name}: {e.Message}", e); }
        catch (MissingMethodException e) { throw new InvalidOperationException($"{name}: bu CorelDRAW sürümünde yok.", e); }
    }

    /// <summary>Nesnenin tür kitaplığındaki bütün sabitler (cdrSelection, cdrPNG...). Sayılar koda yazılmaz.</summary>
    public static Dictionary<string, int> Constants(object o)
    {
        ((IDispatchInfo)o).GetTypeInfo(0, 0, out ITypeInfo info);
        info.GetContainingTypeLib(out ITypeLib lib, out _);
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int count = lib.GetTypeInfoCount();
        for (int i = 0; i < count; i++)
        {
            lib.GetTypeInfoType(i, out TYPEKIND kind);
            if (kind != TYPEKIND.TKIND_ENUM) continue;
            lib.GetTypeInfo(i, out ITypeInfo e);
            e.GetTypeAttr(out IntPtr pa);
            int vars = Marshal.PtrToStructure<TYPEATTR>(pa).cVars;
            e.ReleaseTypeAttr(pa);
            for (int v = 0; v < vars; v++)
            {
                e.GetVarDesc(v, out IntPtr pv);
                try
                {
                    var d = Marshal.PtrToStructure<VARDESC>(pv);
                    var names = new string[1];
                    e.GetNames(d.memid, names, 1, out int got);
                    if (got == 1 && Marshal.GetObjectForNativeVariant(d.desc.lpvarValue) is { } value)
                        map[names[0]] = Convert.ToInt32(value, CultureInfo.InvariantCulture);
                }
                finally { e.ReleaseVarDesc(pv); }
            }
        }
        return map;
    }

    [ComImport, Guid("00020400-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDispatchInfo
    {
        [PreserveSig] int GetTypeInfoCount(out int count);
        void GetTypeInfo(int index, int lcid, out ITypeInfo info);
    }

    // CorelDRAW meşgulken çağrıları geri çevirir; hata vermek yerine bir dakika boyunca yeniden denenir.
    [ComImport, Guid("00000016-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMessageFilter
    {
        [PreserveSig] int HandleInComingCall(int type, IntPtr caller, int ticks, IntPtr info);
        [PreserveSig] int RetryRejectedCall(IntPtr callee, int ticks, int reject);
        [PreserveSig] int MessagePending(IntPtr callee, int ticks, int type);
    }

    private sealed class RetryFilter : IMessageFilter
    {
        public int HandleInComingCall(int type, IntPtr caller, int ticks, IntPtr info) => 0;
        public int RetryRejectedCall(IntPtr callee, int ticks, int reject) => ticks < 60000 ? 250 : -1;
        public int MessagePending(IntPtr callee, int ticks, int type) => 2;
    }

    [DllImport("ole32.dll")] private static extern int CoRegisterMessageFilter(IMessageFilter? filter, out IMessageFilter? old);

    public static void RetryWhenBusy() => CoRegisterMessageFilter(new RetryFilter(), out _);
}
