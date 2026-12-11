using System;
using TPS.Game;

namespace TpmCoop
{
    /// <summary>Career data while joined: the host's career is the one that counts.
    ///
    /// Unlocks (Metagame's unlocked-id set, kudosh purchases), animal adoption offers (Metagame.AnimalAdoptions), outfits, devotion
    /// and map progress live in each player's own career save, not in the level. The client's career is never changed here: it is
    /// that player's own progress and is saved with their profile. Instead, the host refuses a client's action that needs
    /// something the host's career does not have, so the shared museum only ever holds what the host could have made.
    ///
    /// Items: refused only when every sign agrees that the item is locked for the host: it costs kudosh, is not initially available,
    /// and Metagame.HasUnlocked(def) and def.IsAvailable are both false [asm: HasUnlocked is a lookup in an id set at
    /// Metagame+0x248; whether starter items are in that set is not visible, hence the extra checks].
    /// Adoptions: refused when the host's career has no offer with that animal and seed.</summary>
    public static class CareerGate
    {
        const string Why = " (while joined, the host's career decides what is unlocked)";

        public static bool ItemOk(GameItemDefinition def, out string refuse)
        {
            refuse = null;
            if (def == null || !Runner.IsHost) return true;
            try
            {
                var mg = Metagame.Instance;
                if (mg == null || def.Kudosh <= 0 || def.InitiallyAvailable) return true;
                if (mg.HasUnlocked(def) || def.IsAvailable) return true;
                refuse = "the host has not unlocked that item" + Why;
                return false;
            }
            catch (Exception ex) { CoopPlugin.Error("career item check", ex); return true; }
        }

        public static bool AdoptionOk(long def, int seed, out string refuse)
        {
            refuse = null;
            if (!Runner.IsHost) return true;
            if (UiActions.FindAdoption(def, seed) != null) return true;
            refuse = "the host's career has no such adoption offer" + Why;
            return false;
        }
    }
}
