#if NETFRAMEWORK
using System.Reflection;
using System.Runtime.CompilerServices;

namespace RuloDizilim.Program;

/// <summary>Kitaplıkları exe'nin içinden yükler; atölyeye tek dosya gider.</summary>
internal static class Loader
{
    private static readonly Dictionary<string, Assembly> loaded = new(StringComparer.OrdinalIgnoreCase);

    [ModuleInitializer]
    internal static void Install() => AppDomain.CurrentDomain.AssemblyResolve += (_, e) =>
    {
        string name = new AssemblyName(e.Name).Name;
        lock (loaded)
        {
            if (loaded.TryGetValue(name, out var a)) return a;
            using var s = typeof(Loader).Assembly.GetManifestResourceStream("dll/" + name);
            if (s == null) return null;
            var b = new byte[s.Length];
            for (int n = 0; n < b.Length;) n += s.Read(b, n, b.Length - n);
            return loaded[name] = Assembly.Load(b);
        }
    };
}
#endif
