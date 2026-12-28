using System;
using Card;
using DiceUtilities;

namespace ModTheDice.Registries
{
    /// <summary>
    /// Ergonomic DSL for DICEOMANCER's rollable numbers (fixed integers or dice rolls like 1D6 / 2D4).
    /// Implicitly convertible from int so authors can write: new NumberDef[] { 9, NumberDef.Dice(DiceType.D6) }.
    /// </summary>
    public readonly struct NumberDef
    {
        public bool IsDice { get; }
        public int Value { get; }
        public DiceType DiceType { get; }
        public int DiceCount { get; }
        public string State { get; }

        private NumberDef(bool isDice, int value, DiceType diceType, int diceCount, string state)
        {
            IsDice = isDice;
            Value = value;
            DiceType = diceType;
            DiceCount = diceCount;
            State = state;
        }

        public static NumberDef Fixed(int value, string state = "Normal")
            => new NumberDef(false, value, DiceType.D6, 0, state);

        public static NumberDef Dice(DiceType diceType, int count = 1, string state = "Normal")
            => new NumberDef(true, GetMaxFace(diceType) * Math.Max(1, count), diceType, Math.Max(1, count), state);

        public static implicit operator NumberDef(int value) => Fixed(value);

        public RNumberInfo ToRNumberInfo()
        {
            if (!IsDice)
            {
                return new RNumberInfo(Value, false, State, Array.Empty<DiceInfo>());
            }

            var dices = new DiceInfo[DiceCount];
            for (int i = 0; i < DiceCount; i++)
            {
                dices[i] = new DiceInfo(DiceType);
            }
            return new RNumberInfo(Value, true, State, dices);
        }

        private static int GetMaxFace(DiceType t) => t switch
        {
            DiceType.D4 => 4,
            DiceType.D6 => 6,
            DiceType.D8 => 8,
            DiceType.D12 => 12,
            DiceType.D20 => 20,
            _ => 6
        };
    }
}
