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
        internal const string Version = "1.1.2";
        internal const string Display = Version;
        internal const string Name = "PetitPlanetFpsUnlocker";
        internal const string Title = Name + " · " + Version;
    }
}
