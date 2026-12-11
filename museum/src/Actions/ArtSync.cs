extern alias unitycore;
using System;
using TPS.Game;
using V3 = unitycore::UnityEngine.Vector3;
using Col = unitycore::UnityEngine.Color;

namespace TpmCoop
{
    /// <summary>Generated art (paintings, sculptures, portraits) carried with the action that makes it permanent.
    ///
    /// The expedition reward scene generates an exhibit's art on the claiming copy only
    /// (ExpeditionRewardScene._StartExpeditionRewardFlow_d__80 -> DynamicArtManager.GenerateArtData, async) and stores it in the
    /// reward's ExhibitRecord (DynamicArtData, DynamicArtNameData, DynamicArtName). Other copies claimed the same reward with no
    /// art or their own. Now exped.claim carries the record's art ("art", base64) and every copy writes it into its reward
    /// before claiming. Format: int ArtType, 8 longs (ExhibitDefinitionID, FilterID, MaterialID, OrientationID, PlinthID,
    /// PortraitTextureID, PositionsID, PresetID), int n, n x SubjectData (long AnimationID, float AnimationTime, 3 floats
    /// NormalizedSpriteOffset, 3 floats Position, long SubjectID, 4 floats Tint), 6 bytes of DynamicArtNameData, string
    /// DynamicArtName, bool DynamicArtNameDirty. Not live-tested.</summary>
    public static class ArtSync
    {
        /// <summary>The art of an exhibit reward, or null when it has none.</summary>
        internal static string Of(IExpeditionRewardInstance reward)
        {
            try
            {
                var ex = reward == null ? null : reward.TryCast<ExpeditionReward_Exhibit.Instance>();
                if (ex == null) return null;
                var rec = ex.ExhibitRecord;
                var d = rec.DynamicArtData;
                if (d == null || (int)d.ArtType == 0) return null;
                var w = new Sys.W().I((int)d.ArtType)
                    .L(d.ExhibitDefinitionID).L(d.FilterID).L(d.MaterialID).L(d.OrientationID)
                    .L(d.PlinthID).L(d.PortraitTextureID).L(d.PositionsID).L(d.PresetID);
                var subs = d.Subjects;
                int n = subs == null ? 0 : subs.Length;
                w.I(n);
                for (int i = 0; i < n; i++)
                {
                    var s = subs[i];
                    w.L(s.AnimationID).F(s.AnimationTime)
                     .F(s.NormalizedSpriteOffset.x).F(s.NormalizedSpriteOffset.y).F(s.NormalizedSpriteOffset.z)
                     .F(s.Position.x).F(s.Position.y).F(s.Position.z)
                     .L(s.SubjectID).F(s.Tint.r).F(s.Tint.g).F(s.Tint.b).F(s.Tint.a);
                }
                var nd = rec.DynamicArtNameData;
                w.I(nd.AbstractStringIndex).I(nd.EmotionStringIndex).I(nd.FrameworkIndex).I(nd.NonsenseStringIndex)
                 .I(nd.RandomArtNumber).I(nd.TitleStringIndex);
                w.S(rec.DynamicArtName).B(rec.DynamicArtNameDirty);
                return Convert.ToBase64String(w.ToArray());
            }
            catch (Exception ex) { CoopPlugin.Error("art read", ex); return null; }
        }

        /// <summary>Write the host's (or claimer's) art into this copy's reward before it is claimed.</summary>
        internal static void Apply(IExpeditionRewardInstance reward, string art)
        {
            if (string.IsNullOrEmpty(art)) return;
            try
            {
                var ex = reward == null ? null : reward.TryCast<ExpeditionReward_Exhibit.Instance>();
                if (ex == null) return;
                var r = new Sys.R(Convert.FromBase64String(art));
                var rec = ex.ExhibitRecord;
                var d = rec.DynamicArtData ?? new DynamicArtData();
                d.ArtType = (DynamicArtType)r.I();
                d.ExhibitDefinitionID = r.L(); d.FilterID = r.L(); d.MaterialID = r.L(); d.OrientationID = r.L();
                d.PlinthID = r.L(); d.PortraitTextureID = r.L(); d.PositionsID = r.L(); d.PresetID = r.L();
                int n = r.I();
                var subs = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<SubjectData>(n);
                for (int i = 0; i < n; i++)
                {
                    var s = new SubjectData();
                    s.AnimationID = r.L(); s.AnimationTime = r.F();
                    s.NormalizedSpriteOffset = new V3(r.F(), r.F(), r.F());
                    s.Position = new V3(r.F(), r.F(), r.F());
                    s.SubjectID = r.L();
                    s.Tint = new Col(r.F(), r.F(), r.F(), r.F());
                    subs[i] = s;
                }
                d.Subjects = subs;
                rec.DynamicArtData = d;
                var nd = rec.DynamicArtNameData;
                nd.AbstractStringIndex = (byte)r.I(); nd.EmotionStringIndex = (byte)r.I(); nd.FrameworkIndex = (byte)r.I();
                nd.NonsenseStringIndex = (byte)r.I(); nd.RandomArtNumber = (byte)r.I(); nd.TitleStringIndex = (byte)r.I();
                rec.DynamicArtNameData = nd;
                rec.DynamicArtName = r.S();
                rec.DynamicArtNameDirty = r.B();
                ex.ExhibitRecord = rec;
            }
            catch (Exception e) { CoopPlugin.Error("art apply", e); }
        }
    }
}
