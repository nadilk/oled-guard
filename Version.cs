using System.Reflection;
[assembly: AssemblyTitle(Edition.Name)]
[assembly: AssemblyProduct(Edition.Name)]
[assembly: AssemblyDescription(Edition.Name)]
[assembly: AssemblyCompany("nadilk")]
[assembly: AssemblyVersion("2.2.1")]
[assembly: AssemblyFileVersion("2.2.1")]
[assembly: AssemblyInformationalVersion("2.2.1")]

// The binary determines its storage and update channel, even if renamed.
internal static class Edition {
    internal const string PortableFile="OLED-Guard-Portable.exe";
#if PORTABLE
    internal const string Name="OLED Guard Portable";
    internal static readonly bool Portable=true;
#else
    internal const string Name="OLED Guard";
    internal static readonly bool Portable=false;
#endif
}
