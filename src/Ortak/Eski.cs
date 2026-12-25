// Windows 7 için program .NET Framework 4.7.2 ile derlenir; testler Linux'ta .NET 8 ile de çalışır.
// Bu dosya iki tarafta aynı kodun derlenmesini sağlar ve kullanan her projeye bağlantı olarak eklenir.
using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace RuloDizilim
{
    internal static class Sistem
    {
        [SupportedOSPlatformGuard("windows")]
        public static bool Windows => Environment.OSVersion.Platform == PlatformID.Win32NT;

        private static readonly System.Globalization.CultureInfo Turkish = System.Globalization.CultureInfo.GetCultureInfo("tr-TR");
        public static string Tr(FormattableString s) => s.ToString(Turkish);

        public static string Hex(byte[] b) => BitConverter.ToString(b).Replace("-", "");
        public static byte[] FromHex(string s) => Enumerable.Range(0, s.Length / 2).Select(i => Convert.ToByte(s.Substring(i * 2, 2), 16)).ToArray();
        public static string Sha256Hex(byte[] b) { using var h = SHA256.Create(); return Hex(h.ComputeHash(b)); }
    }

#if NETFRAMEWORK
    internal static class EskiEkler
    {
        public static void Deconstruct<K, V>(this KeyValuePair<K, V> p, out K key, out V value) { key = p.Key; value = p.Value; }
        public static V GetValueOrDefault<K, V>(this Dictionary<K, V> d, K key, V otherwise) => d.TryGetValue(key, out var v) ? v : otherwise;
        public static bool Contains(this string s, string part, StringComparison how) => s.IndexOf(part, how) >= 0;
        public static bool StartsWith(this string s, char c) => s.Length > 0 && s[0] == c;
        public static bool EndsWith(this string s, char c) => s.Length > 0 && s[s.Length - 1] == c;
        public static string[] Split(this string s, string by) => s.Split(new[] { by }, StringSplitOptions.None);
        public static void Write(this Stream s, byte[] b) => s.Write(b, 0, b.Length);
        public static void ReadExactly(this Stream s, byte[] b)
        {
            for (int n = 0; n < b.Length;) n += s.Read(b, n, b.Length - n) is > 0 and var k ? k : throw new EndOfStreamException();
        }
    }
#endif
}

#if NETFRAMEWORK
namespace System.Runtime.Versioning
{
    [AttributeUsage(AttributeTargets.Property)]
    internal sealed class SupportedOSPlatformGuardAttribute : Attribute { public SupportedOSPlatformGuardAttribute(string name) { } }
    [AttributeUsage(AttributeTargets.Class)]
    internal sealed class SupportedOSPlatformAttribute : Attribute { public SupportedOSPlatformAttribute(string name) { } }
}
#endif
