using System;
using System.Linq;
using System.Reflection;

namespace TpcCoop.Game
{
    /// <summary>The level id counter by name: Museum's TPS.Core.Entities.ManagedEntityDirectory.NextLevelID (static, public
    /// setter) and TryGetReference(long, out ManagedEntity, bool) [IL-names, Museum 12.1]. Hospital has no central counter
    /// (per-type ids), so Campus is expected to follow Museum; unconfirmed. Null when the names do not resolve, and then
    /// CampusIds does nothing.</summary>
    public sealed class ReflectIds : IIdCounter
    {
        readonly PropertyInfo _next;
        readonly MethodInfo _tryGet;

        ReflectIds(PropertyInfo next, MethodInfo tryGet) { _next = next; _tryGet = tryGet; }

        public static ReflectIds TryCreate()
        {
            var t = Names.Find(Names.IdDirectory);
            var p = Names.Prop(t, Names.IdNext);
            if (p == null || !p.CanWrite || p.GetGetMethod(true) == null || !p.GetGetMethod(true).IsStatic) return null;
            var m = t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                .FirstOrDefault(x => Names.IdLookup.Contains(x.Name) && !x.IsGenericMethodDefinition && x.GetParameters().Length >= 2
                                     && x.GetParameters()[0].ParameterType == typeof(long) && x.GetParameters()[1].IsOut);
            CampusLog.Say("[coop] ids: counter " + t.FullName + "." + p.Name + (m == null ? " (no lookup: SavedId always takes the host's id)" : ", lookup " + m.Name));
            return new ReflectIds(p, m);
        }

        public long Next
        {
            get { return Convert.ToInt64(_next.GetValue(null, null)); }
            set { _next.SetValue(null, ReflectGame.To(value, _next.PropertyType), null); }
        }

        public bool Exists(long id)
        {
            if (_tryGet == null) return false;
            var args = new object[_tryGet.GetParameters().Length];
            args[0] = id;
            for (int i = 2; i < args.Length; i++) args[i] = _tryGet.GetParameters()[i].ParameterType == typeof(bool) ? (object)false : null;
            try { return Convert.ToBoolean(_tryGet.Invoke(null, args)); } catch (Exception) { return false; }
        }
    }
}
