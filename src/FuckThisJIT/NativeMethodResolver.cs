using System;
using System.Reflection;
using System.Reflection.Emit;

namespace FuckThisJIT;

/// <summary>
/// Turns a <c>MonoMethod*</c> from the native recorder into a <see cref="MethodBase"/>. EFT's Unity Mono <c>mscorlib</c>
/// (verified 2026-11-16, EFT 0.16.9.40743) gives <see cref="RuntimeMethodHandle"/> and <see cref="RuntimeTypeHandle"/> an
/// internal <c>.ctor(IntPtr)</c>, and <see cref="MethodBase.GetMethodFromHandle(RuntimeMethodHandle, RuntimeTypeHandle)"/>
/// resolves a handle pair through <c>RuntimeMethodInfo.GetMethodFromHandleInternalType</c>.
/// </summary>
internal static class NativeMethodResolver
{
    private static readonly Func<IntPtr, RuntimeMethodHandle> MakeMethodHandle = CompileConstructor<RuntimeMethodHandle>();
    private static readonly Func<IntPtr, RuntimeTypeHandle> MakeTypeHandle = CompileConstructor<RuntimeTypeHandle>();

    /// <summary>Resolves <paramref name="method"/>, asking the native side for its declaring type.</summary>
    internal static MethodBase Resolve(IntPtr method) => Resolve(method, Native.MethodDeclaringType(method));

    /// <summary>Resolves <paramref name="method"/> against an explicit declaring <c>MonoType*</c>.</summary>
    /// <exception cref="ArgumentException">The handle pair is not a live method.</exception>
    internal static MethodBase Resolve(IntPtr method, IntPtr declaringType) =>
        MethodBase.GetMethodFromHandle(MakeMethodHandle(method), MakeTypeHandle(declaringType));

    /// <summary>
    /// Round-trips a known method of this assembly through the handle constructors and the native declaring-type export, so
    /// a runtime that does not match the verified layout fails the feature at start instead of recording garbage.
    /// </summary>
    /// <exception cref="InvalidOperationException">The round trip does not reproduce the probe method.</exception>
    internal static void SelfTest()
    {
        var probe = typeof(NativeMethodResolver).GetMethod(nameof(SelfTest), BindingFlags.Static | BindingFlags.NonPublic);
        var handle = probe.MethodHandle.Value;
        var declaring = Native.MethodDeclaringType(handle);
        if (declaring != probe.DeclaringType.TypeHandle.Value)
        {
            throw new InvalidOperationException("ftj_method_declaring_type does not return the RuntimeTypeHandle value of the declaring type.");
        }

        var resolved = Resolve(handle, declaring);
        if (resolved is null || resolved.MethodHandle.Value != handle)
        {
            throw new InvalidOperationException("A method pointer did not round-trip through RuntimeMethodHandle/RuntimeTypeHandle.");
        }
    }

    private static Func<IntPtr, THandle> CompileConstructor<THandle>()
    {
        var constructor = typeof(THandle).GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, [typeof(IntPtr)], null)
            ?? throw new MissingMethodException(typeof(THandle).FullName + ".ctor(System.IntPtr)");
        var method = new DynamicMethod("ftj_new_" + typeof(THandle).Name, typeof(THandle), [typeof(IntPtr)], typeof(NativeMethodResolver).Module, true);
        var il = method.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Newobj, constructor);
        il.Emit(OpCodes.Ret);
        return (Func<IntPtr, THandle>)method.CreateDelegate(typeof(Func<IntPtr, THandle>));
    }
}
