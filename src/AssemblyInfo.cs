using System.Reflection;
using PetitPlanetFpsUnlocker;
using System.Runtime.InteropServices;

[assembly: AssemblyTitle(ProductInfo.Name)]
[assembly: AssemblyDescription(ProductInfo.Name)]
[assembly: AssemblyConfiguration("")]
[assembly: AssemblyCompany("Sakuralwq / PetitPlanetFpsUnlocker")]
[assembly: AssemblyProduct(ProductInfo.Name)]
[assembly: AssemblyCopyright("MIT License")]
[assembly: AssemblyVersion(ProductInfo.Version + ".0")]
[assembly: AssemblyFileVersion(ProductInfo.Version + ".0")]
[assembly: AssemblyInformationalVersion(ProductInfo.Display)]
[assembly: ComVisible(false)]

namespace PetitPlanetFpsUnlocker
{
    internal static class ProductInfo
    {
        internal const string Version = "1.0.4";
        internal const string Display = Version;
#if DISABLE_XAML_GENERATED_MAIN
        internal const string Name = "PetitPlanetFpsUnlocker";
#else
        internal const string Name = "PetitPlanetFpsUnlocker Lite";
#endif
        internal const string Title = Name + " · " + Version;
    }
}
