using System;
using System.Collections.Generic;
using System.Reflection;
using Il2CppInterop.Runtime;

namespace TpmCoop
{
    /// <summary>Raises a game event (GameEvents.Raise / RaiseImmediate) correctly from the plugin.
    ///
    /// Why: the game's event structs hold object fields (JobApplicant, Entity...), so Il2CppInterop wraps them as boxed classes
    /// (Il2CppSystem.ValueType). Its generated generic wrapper GameEvents.Raise&lt;TEvent&gt;(ref TEvent) passes the address of the
    /// BOXED OBJECT POINTER as the by-ref argument, where IL2CPP expects the address of the struct data (the non-generic wrappers,
    /// e.g. CharacterLogic.OnStaffHire(ref Hire), unbox it correctly). The game then reads the object header as the event's fields
    /// and writes back through it: both games crashed (c0000005 in coreclr) on the first live client hire (PC run 2026-12-14,
    /// staff-actions step 58, ApplyHire -> RaiseHire). Here the same inflated method is invoked with the unboxed data (boxed
    /// wrappers) or the struct's own address (blittable structs).</summary>
    static class GameEv
    {
        const string RaiseStore = "MethodInfoStoreGeneric_Raise_Public_Void_byref_TEvent_0`1";
        const string ImmediateStore = "MethodInfoStoreGeneric_RaiseImmediate_Public_Void_byref_TEvent_0`1";
        static readonly Dictionary<string, IntPtr> _methods = new Dictionary<string, IntPtr>(StringComparer.Ordinal);

        /// <summary>GameEv.Raise(e): queued, dispatched to the listeners later this frame.</summary>
        internal static void Raise<T>(T e) where T : Il2CppSystem.ValueType { Invoke(RaiseStore, e); }

        /// <summary>GameEv.RaiseImmediate(e): dispatched now.</summary>
        internal static void RaiseImmediate<T>(T e) where T : Il2CppSystem.ValueType { Invoke(ImmediateStore, e); }

        /// <summary>Raise for an event struct with no object fields (a plain blittable struct in the interop, e.g. one holding only an
        /// Entity). The generated wrapper reinterprets such a struct's bytes as an object reference, which is just as broken.</summary>
        internal static void Raise<T>(ref T e) where T : unmanaged { InvokeStruct(RaiseStore, ref e); }

        /// <summary>RaiseImmediate for a blittable event struct.</summary>
        internal static void RaiseImmediate<T>(ref T e) where T : unmanaged { InvokeStruct(ImmediateStore, ref e); }

        static unsafe void InvokeStruct<T>(string store, ref T e) where T : unmanaged
        {
            var ge = TPS.Core.GameEvents.Instance;
            if (ge == null) throw new InvalidOperationException("GameEvents.Instance is null");
            IntPtr method = Method<T>(store);
            IntPtr exc = IntPtr.Zero;
            fixed (T* data = &e)
            {
                void** args = stackalloc void*[1];
                args[0] = data;
                IL2CPP.il2cpp_runtime_invoke(method, IL2CPP.Il2CppObjectBaseToPtrNotNull(ge), args, ref exc);
            }
            Il2CppException.RaiseExceptionIfNecessary(exc);
        }

        static unsafe void Invoke<T>(string store, T e) where T : Il2CppSystem.ValueType
        {
            if (e == null) throw new ArgumentNullException("e");
            var ge = TPS.Core.GameEvents.Instance;
            if (ge == null) throw new InvalidOperationException("GameEvents.Instance is null");
            IntPtr method = Method<T>(store);
            void** args = stackalloc void*[1];
            args[0] = (void*)IL2CPP.il2cpp_object_unbox(IL2CPP.Il2CppObjectBaseToPtrNotNull(e));
            IntPtr exc = IntPtr.Zero;
            IL2CPP.il2cpp_runtime_invoke(method, IL2CPP.Il2CppObjectBaseToPtrNotNull(ge), args, ref exc);
            Il2CppException.RaiseExceptionIfNecessary(exc);
        }

        /// <summary>The inflated IL2CPP method (Raise&lt;T&gt;), from the interop's own per-type store (its static field builds it).</summary>
        static IntPtr Method<T>(string store)
        {
            string key = store + "|" + typeof(T).FullName;
            IntPtr p;
            if (_methods.TryGetValue(key, out p)) return p;
            var nested = typeof(TPS.Core.GameEvents).GetNestedType(store, BindingFlags.NonPublic | BindingFlags.Public);
            if (nested == null) throw new MissingMemberException("GameEvents." + store);
            var f = nested.MakeGenericType(typeof(T)).GetField("Pointer", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            if (f == null) throw new MissingMemberException("GameEvents." + store + ".Pointer");
            p = (IntPtr)f.GetValue(null);
            if (p == IntPtr.Zero) throw new InvalidOperationException("no IL2CPP method for " + store + " with " + typeof(T).FullName);
            _methods[key] = p;
            return p;
        }
    }
}
