using System;
using System.Collections.Generic;
using Card;
using Cysharp.Threading.Tasks;
using Keyword;
using ModTheDice.Logging;
using ModTheDice.Modding;

namespace ModTheDice.Models
{
    /// <summary>
    /// Marks a CustomKeyword subclass for automatic registration into CardKeyWordUtil and Keyword factory.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
    public sealed class DiceKeywordAttribute : Attribute
    {
        public string? Id { get; set; }
        public bool HasNumber { get; set; } = false;
        public bool IsUnique { get; set; } = true;
        public string? IconString { get; set; }
        public bool DisableAutoRegister { get; set; } = false;
    }

    public sealed class RegisteredKeywordMeta
    {
        public string KeywordId { get; set; } = "";
        public Type KeywordType { get; set; } = typeof(CardKeyword);
        public bool HasNumber { get; set; }
        public bool IsUnique { get; set; } = true;
        public string? IconString { get; set; }
        public string SourceModId { get; set; } = "Mod";
    }

    /// <summary>
    /// Ergonomic base class for custom Card Keywords with full CardKeyWordUtil metadata & Tooltip support.
    /// </summary>
    public abstract class CustomKeyword : CardKeyword
    {
        public virtual string KeywordId => GetType().Name;
        public LoadedMod? SourceMod { get; internal set; }

        public int NumberValue => RNumber != null ? RNumber.GetStableIntNumber() : 0;

        public virtual void OnDrawn(CardBase card) { }
        public virtual void OnCasted(CardBase card) { }
        public virtual UniTask OnBattleStart(CardBase card) => UniTask.CompletedTask;
        public virtual UniTask OnAfterCardResolve(CardBase card) => UniTask.CompletedTask;

        public override void OwnerCardBeenDrawn()
        {
            base.OwnerCardBeenDrawn();
            try { OnDrawn(OwnerCard); }
            catch (Exception ex) { ModLog.Error(ex, $"CustomKeyword '{KeywordId}' OnDrawn threw"); }
        }

        public override void CardCasted()
        {
            base.CardCasted();
            try { OnCasted(OwnerCard); }
            catch (Exception ex) { ModLog.Error(ex, $"CustomKeyword '{KeywordId}' OnCasted threw"); }
        }

        public override UniTask BattleStart(CardBase card)
        {
            try { return OnBattleStart(card); }
            catch (Exception ex)
            {
                ModLog.Error(ex, $"CustomKeyword '{KeywordId}' OnBattleStart threw");
                return UniTask.CompletedTask;
            }
        }

        public override UniTask AfterCardResolvePhase(CardBase card)
        {
            try { return OnAfterCardResolve(card); }
            catch (Exception ex)
            {
                ModLog.Error(ex, $"CustomKeyword '{KeywordId}' OnAfterCardResolve threw");
                return UniTask.CompletedTask;
            }
        }
    }

    public static class KeywordRegistry
    {
        private static readonly Dictionary<string, RegisteredKeywordMeta> Keywords =
            new Dictionary<string, RegisteredKeywordMeta>(StringComparer.OrdinalIgnoreCase);

        public static IReadOnlyCollection<RegisteredKeywordMeta> All => Keywords.Values;

        public static void Register(RegisteredKeywordMeta meta)
        {
            Keywords[meta.KeywordId] = meta;
        }

        public static bool TryGet(string? keywordName, out RegisteredKeywordMeta meta)
        {
            if (string.IsNullOrEmpty(keywordName))
            {
                meta = null!;
                return false;
            }
            return Keywords.TryGetValue(keywordName!, out meta);
        }
    }
}
