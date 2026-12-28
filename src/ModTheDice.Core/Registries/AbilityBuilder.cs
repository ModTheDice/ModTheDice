using Ability;
using Card;
using Effects;
using Trigger;
using UnityEngine;

namespace ModTheDice.Registries
{
    /// <summary>
    /// Fluent builder for creating custom Buff/Debuff AbilitySo definitions in C#.
    /// </summary>
    public sealed class AbilityBuilder
    {
        public string AbilityName { get; }
        public AbilityType AbilityType { get; private set; } = AbilityType.Buff;
        public AbilityOwnerShip OwnerShip { get; private set; } = AbilityOwnerShip.All;
        public bool IsUnique { get; private set; }
        public bool IsInRandomPool { get; private set; } = true;
        public Sprite? Icon { get; private set; }
        public string? IconFilePath { get; private set; }
        public TriggerTargetInfo TriggerInfo { get; private set; }
        public EffectInfo? Effect { get; private set; }

        private AbilityBuilder(string abilityName)
        {
            AbilityName = abilityName;
        }

        public static AbilityBuilder Create(string abilityName) => new AbilityBuilder(abilityName);

        public AbilityBuilder WithType(AbilityType type)
        {
            AbilityType = type;
            return this;
        }

        public AbilityBuilder WithOwnerShip(AbilityOwnerShip ownerShip)
        {
            OwnerShip = ownerShip;
            return this;
        }

        public AbilityBuilder Unique(bool unique = true)
        {
            IsUnique = unique;
            return this;
        }

        public AbilityBuilder InRandomPool(bool inPool = true)
        {
            IsInRandomPool = inPool;
            return this;
        }

        public AbilityBuilder WithIcon(Sprite sprite)
        {
            Icon = sprite;
            return this;
        }

        public AbilityBuilder WithIconFile(string fullPath)
        {
            IconFilePath = fullPath;
            return this;
        }

        public AbilityBuilder WithTrigger(string triggerType)
        {
            TriggerInfo = new TriggerTargetInfo { triggerType = triggerType };
            return this;
        }

        public AbilityBuilder WithEffect(EffectInfo effectInfo)
        {
            Effect = effectInfo;
            return this;
        }

        public AbilitySo BuildAbilitySo()
        {
            var so = ScriptableObject.CreateInstance<AbilitySo>();
            so.name = AbilityName;
            so.hideFlags = HideFlags.DontUnloadUnusedAsset;
            so.isInRandomPool = IsInRandomPool;
            so.abilityOwnerShip = OwnerShip;

            if (Icon != null)
            {
                so.abilitySprite = Icon;
            }
            else if (!string.IsNullOrWhiteSpace(IconFilePath))
            {
                so.abilitySprite = AssetLoader.LoadSpriteFromFile(IconFilePath!);
            }

            if (so.abilitySprite == null)
            {
                so.abilitySprite = AssetLoader.CreatePlaceholderSprite(AbilityName, new Color(0.30f, 0.72f, 0.45f, 1f), 64, 64);
            }

            so.abilityInfo = new AbilityInfo
            {
                abilityName = AbilityName,
                abilityType = AbilityType,
                isUnique = IsUnique,
                triggerTargetInfo = TriggerInfo,
                effectInfo = Effect ?? Utilities.EffectUtils.GetDoNothingEffect(),
                abilityColorEs = System.Array.Empty<ColorE>()
            };

            return so;
        }
    }
}
