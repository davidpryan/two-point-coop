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
                // batch 29a: the whole blob is read and checked before the reward's record is touched, so a short or malformed one
                // changes nothing, and its subject count cannot size a native array past what the blob holds
                var r = new Sys.R(Convert.FromBase64String(art));
                int artType = r.I();
                if (artType < 0 || artType >= (int)DynamicArtType.MAX) throw new Sys.BadData("art type " + artType);
                long exDef = r.L(), filter = r.L(), material = r.L(), orientation = r.L(), plinth = r.L(), portrait = r.L(), positions = r.L(), preset = r.L();
                int n = r.Count(60, 256, "art subjects");
                var subs = new SubjectData[n];
                for (int i = 0; i < n; i++)
                {
                    var s = new SubjectData();
                    s.AnimationID = r.L(); s.AnimationTime = r.Fin("art animation time");
                    s.NormalizedSpriteOffset = new V3(r.Fin("art offset"), r.Fin("art offset"), r.Fin("art offset"));
                    s.Position = new V3(r.Fin("art position"), r.Fin("art position"), r.Fin("art position"));
                    s.SubjectID = r.L();
                    s.Tint = new Col(r.Fin("art tint"), r.Fin("art tint"), r.Fin("art tint"), r.Fin("art tint"));
                    subs[i] = s;
                }
                var idx = new byte[6];
                for (int i = 0; i < 6; i++) { int b = r.I(); if (b < 0 || b > 255) throw new Sys.BadData("art name index " + b); idx[i] = (byte)b; }
                string name = r.S();
                bool dirty = r.B();

                var rec = ex.ExhibitRecord;
                var d = rec.DynamicArtData ?? new DynamicArtData();
                d.ArtType = (DynamicArtType)artType;
                d.ExhibitDefinitionID = exDef; d.FilterID = filter; d.MaterialID = material; d.OrientationID = orientation;
                d.PlinthID = plinth; d.PortraitTextureID = portrait; d.PositionsID = positions; d.PresetID = preset;
                var arr = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<SubjectData>(n);
                for (int i = 0; i < n; i++) arr[i] = subs[i];
                d.Subjects = arr;
                rec.DynamicArtData = d;
                var nd = rec.DynamicArtNameData;
                nd.AbstractStringIndex = idx[0]; nd.EmotionStringIndex = idx[1]; nd.FrameworkIndex = idx[2];
                nd.NonsenseStringIndex = idx[3]; nd.RandomArtNumber = idx[4]; nd.TitleStringIndex = idx[5];
                rec.DynamicArtNameData = nd;
                rec.DynamicArtName = name;
                rec.DynamicArtNameDirty = dirty;
                ex.ExhibitRecord = rec;
            }
            catch (Exception e) { CoopPlugin.Error("art apply", e); }
        }
    }
}
