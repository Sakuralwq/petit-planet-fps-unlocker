.assembly extern mscorlib {}
.assembly extern PetitPlanetFpsUnlocker.Tests {}
.assembly Fixture {}
.module Fixture.exe
.corflags 0x00000000
.method private static pinvokeimpl("kernel32.dll" as "LoadLibraryW" unicode winapi)
    native int LoadLibrary(string path) cil managed preservesig {}
.method private static pinvokeimpl("kernel32.dll" as "FreeLibrary" winapi)
    bool FreeLibrary(native int module) cil managed preservesig {}

.method public static int32 Main(string[] args) cil managed
{
 .entrypoint
 .maxstack 6
 .locals init (native int module, class [mscorlib]System.Threading.EventWaitHandle ready,
    class [mscorlib]System.Threading.EventWaitHandle done, bool ok)
 ldarg.0
 ldlen
 conv.i4
 ldc.i4.4
 bne.un fps
 // Long-path loader probe. Use the same absolute DLL and event names without
 // involving secondary managed assembly resolution in an extended directory.
 ldarg.0
 ldc.i4.1
 ldelem.ref
 call native int LoadLibrary(string)
 stloc.0
 ldloc.0
 brtrue loaded
 ldc.i4.2
 ret
loaded:
 ldarg.0
 ldc.i4.2
 ldelem.ref
 call class [mscorlib]System.Threading.EventWaitHandle [mscorlib]System.Threading.EventWaitHandle::OpenExisting(string)
 stloc.1
 ldarg.0
 ldc.i4.3
 ldelem.ref
 call class [mscorlib]System.Threading.EventWaitHandle [mscorlib]System.Threading.EventWaitHandle::OpenExisting(string)
 stloc.2
 ldloc.1
 callvirt instance bool [mscorlib]System.Threading.EventWaitHandle::Set()
 pop
 ldloc.2
 ldc.i4 15000
 callvirt instance bool [mscorlib]System.Threading.WaitHandle::WaitOne(int32)
 stloc.3
 ldloc.0
 call bool FreeLibrary(native int)
 pop
 ldloc.1
 callvirt instance void [mscorlib]System.Threading.WaitHandle::Close()
 ldloc.2
 callvirt instance void [mscorlib]System.Threading.WaitHandle::Close()
 ldloc.3
 brtrue success
 ldc.i4.3
 ret
success:
 ldc.i4.0
 ret
fps:
 ldarg.0
 call int32 RunProbe(string[])
 ret
}

// Keep the loader-only path independent of secondary assembly resolution.
.method private static int32 RunProbe(string[] args) cil managed noinlining
{
 .maxstack 1
 ldarg.0
 call int32 [PetitPlanetFpsUnlocker.Tests]PetitPlanetFpsUnlocker.Tests.ControlledProbe::Run(string[])
 ret
}
