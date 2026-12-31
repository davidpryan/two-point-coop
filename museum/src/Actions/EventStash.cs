using System;
using TPS.Core;

namespace TpmCoop
{
    /// <summary>Takes a deferred game event out of the GameEvents queue so it can be raised later (or dropped).
    ///
    /// Why: a Harmony hook on a listener that takes a ref GameEvent struct (ExpeditionManager.OnExpeditionComplete,
    /// CharacterLogic.OnStaffHire...) breaks Il2CppInterop's native trampoline (live PC runs, Dec 11), so those listeners cannot be
    /// hooked. Raise(ref e) queues a DelayedGameEvent in GameEvents._raisedEvents and ProcessEvents dispatches it to every listener
    /// later in the frame. Hooking the method that raised it, taking the queued object (Sys.Mark before the call, then
    /// <see cref="TakeLast"/>) and calling its IDelayedGameEvent.Raise() ourselves gives back the old "around the listener"
    /// control: the seed or id pin goes around that Raise(), or a client keeps the object until the host's answer arrives.</summary>
    static class EventStash
    {
        /// <summary>Removes and returns the newest event queued since <paramref name="t"/> whose type name contains
        /// <paramref name="match"/> (and not <paramref name="exclude"/>); null if there is none.</summary>
        internal static GameEvents.IDelayedGameEvent TakeLast(Sys.Tap t, string match, string exclude = null)
        {
            if (!t.Valid) return null;
            try
            {
                var ge = GameEvents.Instance;
                var l = ge != null ? ge._raisedEvents : null;
                if (l == null) return null;
                for (int i = l.Count - 1; i >= t.Deferred && i >= 0; i--)
                {
                    var ev = l[i];
                    if (ev == null) continue;
                    string n = TypeName(ev);
                    if (n == null || !n.Contains(match) || (exclude != null && n.Contains(exclude))) continue;
                    l.RemoveAt(i);
                    return ev;
                }
            }
            catch (Exception ex) { CoopPlugin.Error("event stash", ex); }
            return null;
        }

        static string TypeName(Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase o)
        {
            try { return new Il2CppSystem.Object(o.Pointer).GetIl2CppType().ToString(); }
            catch (Exception) { return null; }
        }

        /// <summary>Dispatches a taken event to all its listeners now, then returns it to the pool.</summary>
        internal static void Fire(GameEvents.IDelayedGameEvent ev)
        {
            if (ev == null) return;
            // Batch 26b: a held event (hire waiting for the host's counter, expedition completion) whose level is being torn down or
            // reloaded must not reach its listeners: they would act on objects of that level.
            if (!Sys.LevelUp) { CoopPlugin.Say("[coop] event stash: not in a level; a held event was dropped"); Drop(ev); return; }
            try { ev.Raise(); }
            catch (Exception ex) { CoopPlugin.Error("event stash raise", ex); }
            finally { try { ev.Recycle(); } catch (Exception) { } }
        }

        /// <summary>Drops a taken event: no listener sees it.</summary>
        internal static void Drop(GameEvents.IDelayedGameEvent ev)
        {
            if (ev == null) return;
            try { ev.Recycle(); } catch (Exception) { }
        }
    }
}
