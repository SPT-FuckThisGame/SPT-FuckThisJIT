using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using NUnit.Framework;

namespace FuckThisJIT.Tests;

[TestFixture]
public sealed class ReflectionKeysTests
{
    private readonly ReflectionKeys _keys = new();

    public static class Holder
    {
        public static T Identity<T>(T value) => value;

        public static void Mix<TA, TB>(TA a, TB b, ref TB c)
        {
        }
    }

    public sealed class Outer<T>
    {
        public sealed class Inner<TU>
        {
            public (T, TU) Pair(T first, TU second) => (first, second);
        }
    }

    private MethodBase RoundTrip(MethodBase method)
    {
        var key = _keys.KeyOf(method);
        Assert.That(MethodKey.TryParse(key.ToString(), out var parsed), Is.True, key.ToString());

        var status = _keys.Resolve(parsed, out var resolved, out var detail);

        Assert.That(status, Is.EqualTo(ResolveStatus.Resolved), detail);
        return resolved;
    }

    private static void AssertSameMethod(MethodBase actual, MethodBase expected)
    {
        Assert.That(actual.MethodHandle, Is.EqualTo(expected.MethodHandle));
        Assert.That(actual.MetadataToken, Is.EqualTo(expected.MetadataToken));
    }

    [Test]
    public void PlainInstanceMethod_RoundTrips()
    {
        var method = typeof(string).GetMethod(nameof(string.Substring), [typeof(int)]);

        AssertSameMethod(RoundTrip(method), method);
    }

    [Test]
    public void Constructor_RoundTripsAsConstructor()
    {
        var constructor = typeof(List<int>).GetConstructor(Type.EmptyTypes);

        var resolved = RoundTrip(constructor);

        Assert.That(resolved, Is.InstanceOf<ConstructorInfo>());
        AssertSameMethod(resolved, constructor);
    }

    [Test]
    public void MethodOfConstructedGenericType_KeepsTheTypeArguments()
    {
        var method = typeof(Dictionary<string, List<int[]>>).GetMethod(nameof(Dictionary<string, List<int[]>>.TryGetValue));

        var key = _keys.KeyOf(method);
        var resolved = RoundTrip(method);

        Assert.That(key.TypeArguments, Has.Length.EqualTo(2));
        Assert.That(key.TypeArguments[1].Arguments[0].Kind, Is.EqualTo(TypeKeyKind.SzArray));
        Assert.That(resolved.DeclaringType, Is.EqualTo(typeof(Dictionary<string, List<int[]>>)));
        AssertSameMethod(resolved, method);
    }

    [Test]
    public void GenericMethodInstantiation_KeepsTheMethodArguments()
    {
        var method = typeof(Holder).GetMethod(nameof(Holder.Identity)).MakeGenericMethod(typeof(List<string>));

        var key = _keys.KeyOf(method);
        var resolved = RoundTrip(method);

        Assert.That(key.MethodArguments, Has.Length.EqualTo(1));
        AssertSameMethod(resolved, method);
    }

    [Test]
    public void GenericMethodWithByRefParameter_RoundTrips()
    {
        var method = typeof(Holder).GetMethod(nameof(Holder.Mix)).MakeGenericMethod(typeof(int), typeof(string[,]));

        AssertSameMethod(RoundTrip(method), method);
    }

    [Test]
    public void MethodOfNestedTypeInGenericType_CarriesAllInheritedArguments()
    {
        var method = typeof(Outer<int>.Inner<string>).GetMethod(nameof(Outer<int>.Inner<string>.Pair));

        var key = _keys.KeyOf(method);
        var resolved = RoundTrip(method);

        Assert.That(key.TypeArguments, Has.Length.EqualTo(2));
        AssertSameMethod(resolved, method);
    }

    [Test]
    public void SharedGenericCanon_IsKeyedAsObject()
    {
        var canon = Type.GetType("System.__Canon");
        Assume.That(canon, Is.Not.Null, "this runtime has no System.__Canon");

        Assert.That(_keys.KeyOf(canon), Is.EqualTo(_keys.KeyOf(typeof(object))));
        Assert.That(_keys.KeyOf(typeof(List<>).MakeGenericType(canon)), Is.EqualTo(_keys.KeyOf(typeof(List<object>))));
    }

    [Test]
    public void TypeKeys_RoundTripArraysByRefAndPointers()
    {
        var types = new[]
        {
            typeof(int[]),
            typeof(string[][]),
            typeof(int[,]),
            typeof(int).MakeArrayType(1),
            typeof(List<int[]>[]),
            typeof(int).MakeByRefType(),
            typeof(Dictionary<string, int>).MakeByRefType(),
            typeof(int).MakePointerType(),
            typeof(Outer<int>.Inner<string[]>)
        };

        foreach (var type in types)
        {
            var key = _keys.KeyOf(type);
            Assert.That(TypeKey.TryParse(key.ToString(), out var parsed), Is.True, type.ToString());
            var status = _keys.Resolve(parsed, out var resolved, out var detail);
            Assert.That(status, Is.EqualTo(ResolveStatus.Resolved), type + ": " + detail);
            Assert.That(resolved, Is.EqualTo(type));
        }
    }

    [Test]
    public void SzArrayAndRankOneArray_GetDifferentKeys()
    {
        Assert.That(_keys.KeyOf(typeof(int[])), Is.Not.EqualTo(_keys.KeyOf(typeof(int).MakeArrayType(1))));
    }

    [Test]
    public void OpenGenericMethodAndDynamicMethod_HaveNoStableKey()
    {
        var open = typeof(Holder).GetMethod(nameof(Holder.Identity));
        var dynamicMethod = new DynamicMethod("probe", typeof(void), Type.EmptyTypes);
        dynamicMethod.GetILGenerator().Emit(OpCodes.Ret);

        Assert.Throws<NotSupportedException>(() => _keys.KeyOf(open));
        Assert.Throws<NotSupportedException>(() => _keys.KeyOf(typeof(Dictionary<,>)));
        Assert.Throws<NotSupportedException>(() => _keys.KeyOf(dynamicMethod));
    }

    [Test]
    public void UnknownAssembly_IsUnavailable()
    {
        var key = new MethodKey("Definitely.Not.An.Assembly", TestKeys.Mvid, 0x06000001);

        Assert.That(_keys.Resolve(key, out var method, out var detail), Is.EqualTo(ResolveStatus.AssemblyUnavailable));
        Assert.That(method, Is.Null);
        Assert.That(detail, Does.Contain("Definitely.Not.An.Assembly"));
    }

    [Test]
    public void DifferentModuleVersion_IsAMismatch()
    {
        var real = _keys.KeyOf(typeof(string).GetMethod(nameof(string.Substring), [typeof(int)]));
        var stale = new MethodKey(real.AssemblyName, TestKeys.Mvid, real.Token);

        Assert.That(_keys.Resolve(stale, out _, out _), Is.EqualTo(ResolveStatus.MvidMismatch));
    }

    [Test]
    public void TokenThatNoLongerExists_IsUnresolvable()
    {
        var real = _keys.KeyOf(typeof(string).GetMethod(nameof(string.Substring), [typeof(int)]));
        var broken = new MethodKey(real.AssemblyName, real.Mvid, 0x06FFFFFF);

        Assert.That(_keys.Resolve(broken, out var method, out _), Is.EqualTo(ResolveStatus.Unresolvable));
        Assert.That(method, Is.Null);
    }

    [Test]
    public void GenericArgumentsThatViolateConstraints_AreUnresolvable()
    {
        // Nullable<T> requires a struct; string is not one.
        var nullableKey = _keys.KeyOf(typeof(int?).GetProperty(nameof(Nullable<int>.HasValue)).GetMethod);
        var stringKey = _keys.KeyOf(typeof(string));
        var invalid = new MethodKey(nullableKey.AssemblyName, nullableKey.Mvid, nullableKey.Token, [stringKey]);

        Assert.That(_keys.Resolve(invalid, out _, out _), Is.EqualTo(ResolveStatus.Unresolvable));
    }

    [Test]
    public void Keys_AreStableAcrossInstances()
    {
        var method = typeof(Enumerable).GetMethods().First(m => m.Name == nameof(Enumerable.Select) && m.GetParameters()[1].ParameterType.GetGenericArguments().Length == 2)
            .MakeGenericMethod(typeof(int), typeof(string));

        Assert.That(new ReflectionKeys().KeyOf(method), Is.EqualTo(new ReflectionKeys().KeyOf(method)));
    }
}
