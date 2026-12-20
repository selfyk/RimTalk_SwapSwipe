using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace RimTalkSwapSwipe
{
    // Central place for words that trigger swaps. Add synonyms to these lists; no other code needs to change.
    public static class SwapIntent
    {
        public enum Kind { None, Apparel, Item, Weapon }

        // Words meaning clothing or worn gear (English and Indonesian)
        public static readonly string[] ApparelWords =
        {
            "apparel", "clothes", "clothing", "outfit", "outfits", "wearable", "wearables", "gear", "armor", "armour",
            "shirt", "pants", "jacket", "helmet", "vest",
            "baju", "pakaian", "kemeja", "kaos", "celana", "jaket", "topi", "helm", "rompi"
        };

        // Words meaning inventory items
        public static readonly string[] ItemWords =
        {
            "item", "items", "inventory", "meal", "meals", "medicine", "medicines", "ration", "food", "wood",
            "barang", "makanan", "obat"
        };

        // Words meaning weapons
        public static readonly string[] WeaponWords =
        {
            "weapon", "weapons", "gun", "rifle", "revolver", "knife", "sword", "pistol", "shotgun",
            "senjata", "senapan"
        };

        // Verbs that turn a message into a request to swap
        public static readonly string[] SwapVerbs = { "swap", "swaps", "swapping", "trade", "trades", "exchange", "switch", "tukar", "bertukar" };
		
        // Phrases that ask for "whoever is close" instead of a named colonist. Never acceptable as a partner.
        public static readonly string[] VagueTargetWords =
        {
            "nearby", "nearest", "closest", "near", "someone", "somebody", "anyone", "anybody",
            "person", "people", "colonist", "colonists", "guy", "girl", "one", "neighbor", "neighbour"
        };

        // True when a message asks to swap with an unnamed partner
        public static bool IsVagueTargetRequest(string textLower) =>
            ContainsWord(textLower, SwapVerbs) && ContainsWord(textLower, VagueTargetWords);

        // Whole-word match, so "hat" does not match "that"
        public static bool ContainsWord(string text, IEnumerable<string> words) =>
            words.Any(w => Regex.IsMatch(text, $@"\b{Regex.Escape(w)}\b"));

        // Returns what kind of swap a player COMMAND asks for, or None.
        // Questions ("do you want to swap apparel?") are not commands.
        public static Kind ClassifyCommand(string textLower)
        {
            if (string.IsNullOrEmpty(textLower)) return Kind.None;

            // Explicit action tokens always count as commands, even inside a question
            if (Regex.IsMatch(textLower, @"\bswap_apparel\b")) return Kind.Apparel;
            if (Regex.IsMatch(textLower, @"\bswap_item\b")) return Kind.Item;
            if (Regex.IsMatch(textLower, @"\bswap_weapon\b")) return Kind.Weapon;

            // Questions are not commands
            if (textLower.Contains("?")) return Kind.None;

            // Plain words need a swap verb to count as a command
            if (!ContainsWord(textLower, SwapVerbs)) return Kind.None;

            if (ContainsWord(textLower, WeaponWords)) return Kind.Weapon;
            if (ContainsWord(textLower, ApparelWords)) return Kind.Apparel;
            if (ContainsWord(textLower, ItemWords)) return Kind.Item;
            return Kind.None;
        }
    }
}