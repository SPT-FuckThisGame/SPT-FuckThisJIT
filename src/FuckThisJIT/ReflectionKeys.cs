using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;

namespace FuckThisJIT;

/// <summary>
/// Converts runtime methods and types to their stable keys and back. Holds small caches (assembly names, module ids,
/// loaded assemblies by name), so use one instance from one thread.
/// </summary>
internal sealed class ReflectionKeys
{
    private const string CanonTypeName = "System.__Canon";

    private readonly Dictionary<Assembly, string> _assemblyNames = new();
    private readonly Dictionary<Module, Guid> _moduleIds = new();
    private readonly Dictionary<string, List<Assembly>> _loaded = new(StringComparer.Ordinal);
    private readonly HashSet<string> _unavailable = new(StringComparer.Ordinal);
    private int _knownAssemblyCount = -1;

    /// <summary>
    /// Builds the key of a compiled method. A shared-generic instantiation (<c>System.__Canon</c> arguments) is keyed with
    /// <see cref="object"/> in its place: compiling any reference-type instantiation yields the shared code.
    /// </summary>
    /// <exception cref="NotSupportedException">The method has no stable identity (no token, dynamic or multi-module assembly, open generic).</exception>
    internal MethodKey KeyOf(MethodBase method)
    {
        if (method is DynamicMethod)
        {
            throw new NotSupportedException("The method is a dynamic method.");
        }

        var token = method.MetadataToken;
        if (token == 0)
        {
            throw new NotSupportedException("The method has no metadata token.");
        }

        var module = method.Module;
        var assembly = module.Assembly;
        if (assembly.IsDynamic)
        {
            throw new NotSupportedException("The method belongs to a dynamic assembly.");
        }

        if (module != assembly.ManifestModule)
        {
            throw new NotSupportedException("The method belongs to a secondary module.");
        }

        var declaring = method.DeclaringType;
        var typeArguments = declaring != null && declaring.IsGenericType ? KeysOf(declaring.GetGenericArguments()) : null;
        var methodArguments = method.IsGenericMethod ? KeysOf(method.GetGenericArguments()) : null;
        return new MethodKey(AssemblyNameOf(assembly), ModuleIdOf(module), token, typeArguments, methodArguments);
    }

    /// <summary>Builds the key of a closed type.</summary>
    /// <exception cref="NotSupportedException">The type is or contains a generic parameter, or lives in a dynamic assembly.</exception>
    internal TypeKey KeyOf(Type type)
    {
        if (type.IsByRef)
        {
            return TypeKey.ByRef(KeyOf(type.GetElementType()));
        }

        if (type.IsPointer)
        {
            return TypeKey.Pointer(KeyOf(type.GetElementType()));
        }

        if (type.IsArray)
        {
            var element = type.GetElementType();
            var elementKey = KeyOf(element);
            var rank = type.GetArrayRank();
            return rank == 1 && type == element.MakeArrayType() ? TypeKey.SzArray(elementKey) : TypeKey.MultiArray(elementKey, rank);
        }

        if (type.ContainsGenericParameters)
        {
            throw new NotSupportedException("The type contains a generic parameter.");
        }

        if (type.FullName == CanonTypeName)
        {
            return KeyOf(typeof(object));
        }

        var definition = type.IsGenericType ? type.GetGenericTypeDefinition() : type;
        var module = definition.Module;
        var assembly = module.Assembly;
        if (assembly.IsDynamic)
        {
            throw new NotSupportedException("The type belongs to a dynamic assembly.");
        }

        var arguments = type.IsGenericType ? KeysOf(type.GetGenericArguments()) : null;
        return TypeKey.Definition(AssemblyNameOf(assembly), ModuleIdOf(module), definition.MetadataToken, arguments);
    }

    /// <summary>
    /// Resolves a method key, loading its assembly by simple name when needed. Any failure to materialise the method is
    /// reported as a status instead of an exception: reflection over foreign metadata throws a wide set of exception types
    /// for the same underlying condition (the key no longer matches the build).
    /// </summary>
    internal ResolveStatus Resolve(MethodKey key, out MethodBase method, out string detail)
    {
        method = null;
        var status = FindModule(key.AssemblyName, key.Mvid, out var module, out detail);
        if (status != ResolveStatus.Resolved)
        {
            return status;
        }

        status = ResolveAll(key.TypeArguments, out var typeArguments, out detail);
        if (status != ResolveStatus.Resolved)
        {
            return status;
        }

        status = ResolveAll(key.MethodArguments, out var methodArguments, out detail);
        if (status != ResolveStatus.Resolved)
        {
            return status;
        }

        try
        {
            method = MaterialiseMethod(module, key.Token, typeArguments, methodArguments);
        }
        catch (Exception exception)
        {
            detail = exception.GetType().Name + ": " + exception.Message;
            return ResolveStatus.Unresolvable;
        }

        return method == null ? ResolveStatus.Unresolvable : ResolveStatus.Resolved;
    }

    /// <summary>Resolves a type key; see <see cref="Resolve(MethodKey, out MethodBase, out string)"/> for the failure contract.</summary>
    internal ResolveStatus Resolve(TypeKey key, out Type type, out string detail)
    {
        type = null;
        detail = null;
        if (key.Kind != TypeKeyKind.Definition)
        {
            var status = Resolve(key.Element, out var element, out detail);
            if (status != ResolveStatus.Resolved)
            {
                return status;
            }

            try
            {
                type = key.Kind switch
                {
                    TypeKeyKind.SzArray => element.MakeArrayType(),
                    TypeKeyKind.Array => element.MakeArrayType(key.Rank),
                    TypeKeyKind.ByRef => element.MakeByRefType(),
                    _ => element.MakePointerType()
                };
            }
            catch (Exception exception)
            {
                detail = exception.GetType().Name + ": " + exception.Message;
                return ResolveStatus.Unresolvable;
            }

            return ResolveStatus.Resolved;
        }

        var moduleStatus = FindModule(key.AssemblyName, key.Mvid, out var module, out detail);
        if (moduleStatus != ResolveStatus.Resolved)
        {
            return moduleStatus;
        }

        var argumentStatus = ResolveAll(key.Arguments, out var arguments, out detail);
        if (argumentStatus != ResolveStatus.Resolved)
        {
            return argumentStatus;
        }

        try
        {
            var definition = module.ResolveType(key.Token);
            type = arguments == null ? definition : definition.MakeGenericType(arguments);
        }
        catch (Exception exception)
        {
            detail = exception.GetType().Name + ": " + exception.Message;
            return ResolveStatus.Unresolvable;
        }

        return ResolveStatus.Resolved;
    }

    /// <summary>
    /// Resolves the method definition by token (open, no generic context), then instantiates it: the declaring type through
    /// <see cref="MethodBase.GetMethodFromHandle(RuntimeMethodHandle, RuntimeTypeHandle)"/> with the closed type, the method
    /// through <c>MakeGenericMethod</c>. <c>Module.ResolveMethod</c> with generic arguments is not used: the runtimes differ on
    /// whether a MethodDef token honours them.
    /// </summary>
    private static MethodBase MaterialiseMethod(Module module, int token, Type[] typeArguments, Type[] methodArguments)
    {
        var method = module.ResolveMethod(token);
        if (method == null)
        {
            return null;
        }

        if (typeArguments != null)
        {
            var closed = method.DeclaringType.MakeGenericType(typeArguments);
            method = MethodBase.GetMethodFromHandle(method.MethodHandle, closed.TypeHandle);
        }

        if (methodArguments != null)
        {
            method = ((MethodInfo)method).MakeGenericMethod(methodArguments);
        }

        return method;
    }

    private TypeKey[] KeysOf(Type[] types)
    {
        var keys = new TypeKey[types.Length];
        for (var i = 0; i < types.Length; i++)
        {
            keys[i] = KeyOf(types[i]);
        }

        return keys;
    }

    private ResolveStatus ResolveAll(TypeKey[] keys, out Type[] types, out string detail)
    {
        types = null;
        detail = null;
        if (keys.Length == 0)
        {
            return ResolveStatus.Resolved;
        }

        var resolved = new Type[keys.Length];
        for (var i = 0; i < keys.Length; i++)
        {
            var status = Resolve(keys[i], out resolved[i], out detail);
            if (status != ResolveStatus.Resolved)
            {
                return status;
            }
        }

        types = resolved;
        return ResolveStatus.Resolved;
    }

    private string AssemblyNameOf(Assembly assembly)
    {
        if (!_assemblyNames.TryGetValue(assembly, out var name))
        {
            name = assembly.GetName().Name;
            _assemblyNames.Add(assembly, name);
        }

        return name;
    }

    private Guid ModuleIdOf(Module module)
    {
        if (!_moduleIds.TryGetValue(module, out var id))
        {
            id = module.ModuleVersionId;
            _moduleIds.Add(module, id);
        }

        return id;
    }

    private ResolveStatus FindModule(string assemblyName, Guid mvid, out Module module, out string detail)
    {
        module = null;
        detail = null;
        var candidates = FindAssemblies(assemblyName);
        if (candidates == null)
        {
            detail = "assembly '" + assemblyName + "' is not loaded and cannot be loaded";
            return ResolveStatus.AssemblyUnavailable;
        }

        foreach (var assembly in candidates)
        {
            var candidate = assembly.ManifestModule;
            if (ModuleIdOf(candidate) == mvid)
            {
                module = candidate;
                return ResolveStatus.Resolved;
            }
        }

        detail = "assembly '" + assemblyName + "' has a different module version id";
        return ResolveStatus.MvidMismatch;
    }

    private List<Assembly> FindAssemblies(string name)
    {
        if (_loaded.TryGetValue(name, out var list))
        {
            return list;
        }

        RefreshLoaded();
        if (_loaded.TryGetValue(name, out list))
        {
            return list;
        }

        if (_unavailable.Contains(name))
        {
            return null;
        }

        try
        {
            Assembly.Load(new AssemblyName { Name = name });
        }
        catch (Exception exception) when (exception is IOException or BadImageFormatException or ArgumentException)
        {
            _unavailable.Add(name);
            return null;
        }

        RefreshLoaded(force: true);
        if (_loaded.TryGetValue(name, out list))
        {
            return list;
        }

        _unavailable.Add(name);
        return null;
    }

    private void RefreshLoaded(bool force = false)
    {
        var assemblies = AppDomain.CurrentDomain.GetAssemblies();
        if (!force && assemblies.Length == _knownAssemblyCount)
        {
            return;
        }

        _knownAssemblyCount = assemblies.Length;
        _loaded.Clear();
        foreach (var assembly in assemblies)
        {
            if (assembly.IsDynamic)
            {
                continue;
            }

            var name = AssemblyNameOf(assembly);
            if (!_loaded.TryGetValue(name, out var list))
            {
                list = [];
                _loaded.Add(name, list);
            }

            list.Add(assembly);
        }
    }
}
