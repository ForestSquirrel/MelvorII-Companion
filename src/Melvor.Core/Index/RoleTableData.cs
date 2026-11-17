namespace Melvor.Core.Index;

/// <summary>
/// Classified edge patterns, checked against game data 0.11.6-alpha.1. Keep grouped by role and
/// sorted inside each group. Regenerate the candidate list with `melvor-cli patterns &lt;data&gt; Item`.
/// </summary>
internal static class RoleTableData
{
    private const string Item = "Item";
    private static RoleEntry Produces => new(EdgeRole.Produces, Item);
    private static RoleEntry Drops => new(EdgeRole.Drops, Item);
    private static RoleEntry Rewards => new(EdgeRole.Rewards, Item);
    private static RoleEntry Consumes => new(EdgeRole.Consumes, Item);
    private static RoleEntry ConsumesOnce => new(EdgeRole.Consumes, Item, CostKind.OneTime);
    private static RoleEntry Upkeep => new(EdgeRole.Consumes, Item, CostKind.Upkeep);
    private static RoleEntry AutomationFee => new(EdgeRole.Consumes, Item, CostKind.Automation);
    private static RoleEntry Requires => new(EdgeRole.Requires, Item);
    private static RoleEntry Ref(string targetType) => new(EdgeRole.Reference, targetType);

    private const string Currency = "Currency";
    private static RoleEntry CurrencyDrops => new(EdgeRole.Drops, Currency);
    private static RoleEntry CurrencyRewards => new(EdgeRole.Rewards, Currency);
    private static RoleEntry CurrencyCost => new(EdgeRole.Consumes, Currency);
    private static RoleEntry CurrencyCostOnce => new(EdgeRole.Consumes, Currency, CostKind.OneTime);

    public static readonly Dictionary<string, RoleEntry> Entries = new(StringComparer.Ordinal)
    {
        // ---- Produces: an action's main product ----
        ["ArtisanRecipe|Products[].Item"] = Produces,
        ["CookingRecipe|Products[].Item"] = Produces,
        ["FarmingRecipe|Product.Item"] = Produces,
        ["FiremakingRecipe|Products[].Item"] = Produces,
        ["GrainMillRecipe|Product.Item"] = Produces,
        ["HerbloreRecipe|Products[].Item"] = Produces,
        ["HuntingAnimal|Products[].Item"] = Produces,
        ["ItemUpgrade|UpgradedItem"] = Produces,
        ["MiningRecipe|Product.Item"] = Produces,
        ["RanchingAnimal|Products[].Item"] = Produces,
        ["WoodcuttingRecipe|Product.Item"] = Produces,

        // ---- Drops: random/secondary results, loot tables ----
        ["AgilityCoursePath|RandomObstacleProducts[].Item"] = Drops,
        ["AstrologyItemEvent|Item"] = Drops,
        ["Dungeon|Rewards.ItemTables[].Table[].Item"] = Drops,
        ["Enemy|Drops.FixedItems[].Item"] = Drops,
        ["Enemy|Drops.ItemTables[].Table[].Item"] = Drops,
        ["FiremakingEvent|Reward.Item"] = Drops,
        ["FishingRecipe|JunkItem"] = Drops,
        ["FishingRecipe|RandomProducts[].Item"] = Drops,
        ["FishingRecipe|SpecialProducts[].Item"] = Drops,
        ["HuntingAnimal|SurveyingProducts[].Item"] = Drops,
        ["HuntingAnimalSpecies|ExtraProducts[].Item"] = Drops,
        ["Item|Capabilities.MelvorBase:Openable.DropTable[].Item"] = Drops,
        ["MiningRecipe|RandomProductsPerHit[].Item"] = Drops,
        ["ThievingRecipe|CommonDropTable[].Item"] = Drops,
        ["ThievingRecipe|CompletionDropTable[].Item"] = Drops,
        ["ThievingRecipe|RareDropTable[].Item"] = Drops,
        ["WoodcuttingRecipe|RandomProductsPerCut[].Item"] = Drops,
        ["WoodcuttingRecipe|RandomProductsPerHit[].Item"] = Drops,

        // ---- Rewards: fixed grants (completion, purchase, opening) ----
        ["AgilityCourse|CompletionRewards.Items[].Item"] = Rewards,
        ["AgilityCourse|TimedCompletionRewards[].Items[].Item"] = Rewards,
        ["AstralOfferingsRewardMode|Rewards[].Item"] = Rewards,
        ["Dungeon|Rewards.FixedItems[].Item"] = Rewards,
        ["Item|Capabilities.MelvorBase:Openable.AlwaysDrops[].Item"] = Rewards,
        ["Quest|Rewards.Items[].Item"] = Rewards,
        ["SacrificialAnvilRewardMode|Collectables[].Item"] = Rewards,
        ["ShopPurchase|Provides.Items[].Item"] = Rewards,

        // ---- Consumes: ingredients and costs ----
        ["AgilityCourse|EntryCost.Items[].Item"] = Consumes,
        ["ArtisanRecipe|Ingredients.Items[].Item"] = Consumes,
        ["CookingRecipe|Ingredients.Items[].Item"] = Consumes,
        ["FarmingRecipe|AutomationCosts.Items[].Item"] = AutomationFee,
        ["FarmingRecipe|Ingredients.Items[].Item"] = Consumes,
        ["FiremakingRecipe|Ingredients.Items[].Item"] = Consumes,
        ["GrainMillRecipe|Ingredients.Items[].Item"] = Consumes,
        ["HerbloreRecipe|Ingredients.Items[].Item"] = Consumes,
        ["Imbuement|RuneCosts[].Item"] = Consumes,
        ["ItemUpgrade|Costs.Items[].Item"] = Consumes,
        ["MagicSpell|RuneCosts[].Item"] = Consumes,
        ["Quest|Steps[].TasksInOrder[].Costs.Items[].Item"] = ConsumesOnce,
        ["RanchingAnimal|Eats[].Item"] = Upkeep,
        ["RanchingAnimal|Treats[].Item"] = Upkeep,
        ["RanchingEnclosure|Costs.Items[].Item"] = ConsumesOnce,
        ["RanchingEnclosureUpgrade|Costs.Items[].Item"] = ConsumesOnce,
        ["ShopPurchase|Costs.Items[].Item"] = Consumes,

        // ---- Requires: must be held/equipped/obtained, not used up ----
        ["AgilityCourse|Requirements[]<ItemStatistic>.Data.Item"] = Requires,
        ["ArtisanRecipe|Requirements[]<ToolbeltItemEquipped>.Data.Item"] = Requires,
        ["CombatArea|UnlockRequirements[]<ToolbeltItemEquipped>.Data.Item"] = Requires,
        ["Dungeon|UnlockRequirements[]<EquipmentItemEquipped>.Data.Item"] = Requires,
        ["Dungeon|UnlockRequirements[]<ToolbeltItemEquipped>.Data.Item"] = Requires,
        ["HerbloreRecipe|Requirements[]<ItemStatistic>.Data.Item"] = Requires,
        // Optional bait: listed under "used in" but kept out of the production graph.
        ["HuntingAnimal|PreferredBait"] = Requires,
        ["HuntingAnimal|Requirements[]<ToolbeltItemEquipped>.Data.Item"] = Requires,
        ["MagicSpell|UnlockRequirements[]<EquipmentItemEquipped>.Data.Item"] = Requires,
        ["MiningRecipe|Requirements[]<ToolbeltItemEquipped>.Data.Item"] = Requires,
        ["Quest|Steps[].TasksInOrder[].Goals[]<ActionGainItem>.Data.Item"] = Requires,
        ["ThievingDistraction|Requirements[]<ItemStatistic>.Data.Item"] = Requires,
        ["ThievingDistraction|Requirements[]<ToolbeltItemEquipped>.Data.Item"] = Requires,
        ["ThievingHeistBonus|Requirements[]<ItemStatistic>.Data.Item"] = Requires,
        ["ThievingLocation|Requirements[]<ToolbeltItemEquipped>.Data.Item"] = Requires,
        ["ThievingRecipe|AccessRequirements[]<ToolbeltItemEquipped>.Data.Item"] = Requires,
        ["ThievingRecipe|Requirements[]<ToolbeltItemEquipped>.Data.Item"] = Requires,
        ["WoodcuttingRecipe|Requirements[]<ToolbeltItemEquipped>.Data.Item"] = Requires,

        // ---- Reference: known links that are not acquisition/use (UI, modifiers, membership) ----
        ["BankNavigationOption|Requirements[]<ItemStatistic>.Data.Item"] = Ref(Item),
        ["CombatArea|Enemies[]"] = Ref("Enemy"),
        ["CombatNavigationOption|Requirements[]<ItemStatistic>.Data.Item"] = Ref(Item),
        ["Enemy|Passives[]"] = Ref("CombatPassive"),
        ["EntityConfig|Animals[].Id"] = Ref("RanchingAnimal"),
        ["EntityConfig|Areas[].Id"] = Ref("Dungeon"),
        ["EntityConfig|EssenceItems[].Id"] = Ref(Item),
        ["EntityConfig|GrainMillRecipes[].Id"] = Ref("GrainMillRecipe"),
        ["EntityConfig|ItemCompletionOrder[].Id"] = Ref(Item),
        ["EntityConfig|Pets[].Id"] = Ref("Pet"),
        ["EntityConfig|PotionGroups[].Id"] = Ref("HerblorePotionGroup"),
        ["EntityConfig|Purchases[].Id"] = Ref("ShopPurchase"),
        ["EntityConfig|Recipes[].Id"] = Ref("*Recipe"),
        ["EntityConfig|StoneItems[].Id"] = Ref(Item),
        ["EquipmentSetBonus|Bonuses[].Modifiers.Component[].LocalContext.Rune"] = Ref(Item),
        ["EquipmentSetBonus|Items[]"] = Ref(Item),
        ["FiremakingBonfire|Bonuses.Component[].LocalContext.Item"] = Ref(Item),
        ["GrainMill|StorageItems[]"] = Ref(Item),
        ["HerbloreRecipe|PotionGroup"] = Ref("HerblorePotionGroup"),
        ["HuntingAnimal|TrapType"] = Ref("HuntingTrapType"),
        // The base item being upgraded; it is also listed in Costs.Items (with its quantity).
        ["ItemUpgrade|RootItems[]"] = Ref(Item),
        // Capability keys that collide with item ids (the "Compost" item vs the Compost capability).
        ["Item|Capabilities.MelvorBase:Compost"] = Ref("Capability"),
        ["Item|Capabilities.MelvorBase:Equipment.Attacks[].Attack"] = Ref("Attack"),
        ["Item|Capabilities.MelvorBase:Equipment.Bonuses.Component[].LocalContext.Rune"] = Ref(Item),
        ["Item|Capabilities.MelvorBase:HuntingTrap.TrapType"] = Ref("HuntingTrapType"),
        ["Item|Capabilities.MelvorBase:Toolbelt.Bonuses.Component[].LocalContext.Item"] = Ref(Item),
        ["Item|Capabilities.MelvorBase:Toolbelt.Bonuses.Component[].LocalContext.Recipe"] = Ref("ArtisanRecipe"),
        ["Item|Capabilities.MelvorBase:Toolbelt.ConsumesOn[]<MiningMineRock>.Data.Recipe"] = Ref("MiningRecipe"),
        ["LegacySkillNavigationOption|Requirements[]<FarmingRecipe>.Data.Recipe"] = Ref("FarmingRecipe"),
        ["LegacySkillNavigationOption|Requirements[]<ItemStatistic>.Data.Item"] = Ref(Item),
        ["MasteryGuildBonus|Rewards.Bonuses.Component[].LocalContext.Item"] = Ref(Item),
        ["MasteryGuildTask|ConditionGoal<ItemStatistic>.Data.Item"] = Ref(Item),
        ["MasteryGuildTask|ConditionGoal<PetUnlocked>.Data.Pet"] = Ref("Pet"),
        ["MasteryGuildTask|ConditionGoal<RanchingAnimalStatistic>.Data.Animal"] = Ref("RanchingAnimal"),
        ["MasteryGuildTask|Goal<ActionGainItem>.Data.Item"] = Ref(Item),
        ["MasteryGuildTask|Goal<ArtisanPreserveItem>.Data.Item"] = Ref(Item),
        ["MasteryGuildTask|Goal<CookRecipe>.Data.Recipe"] = Ref("CookingRecipe"),
        ["MasteryGuildTask|Goal<FiremakingBurnRecipe>.Data.Recipe"] = Ref("FiremakingRecipe"),
        ["MasteryGuildTask|Goal<MiningMineRock>.Data.Recipe"] = Ref("MiningRecipe"),
        ["MasteryGuildTask|Goal<PreserveHerbloreItem>.Data.Item"] = Ref(Item),
        ["MasteryGuildTask|TriggerGoal<EquipmentItemEquipped>.Data.Item"] = Ref(Item),
        ["MasteryGuildTask|TriggerGoal<RanchingSameAnimalCount>.Data.Animal"] = Ref("RanchingAnimal"),
        ["MasteryGuildTask|TriggerGoal<ToolbeltItemEquipped>.Data.Item"] = Ref(Item),
        // Ores' smelted bar (e.g. Copper Ore → Copper Bar): only drops with a BarItemChance bonus (base 0),
        // so it isn't listed as a way to get the bar; the Mining calculator shows it when the bonus exists.
        ["MiningRecipe|BarItem"] = Ref(Item),
        ["Quest|Steps[].TasksInOrder[].Goals[]<ArtisanCreateRecipe>.Data.Recipe"] = Ref("ArtisanRecipe"),
        ["Quest|Steps[].TasksInOrder[].Goals[]<FarmingPlantRecipe>.Data.Recipe"] = Ref("FarmingRecipe"),
        ["Quest|Steps[].TasksInOrder[].Goals[]<FiremakingBurnRecipe>.Data.Recipe"] = Ref("FiremakingRecipe"),
        ["RanchingEnclosure|Animals[]"] = Ref("RanchingAnimal"),
        ["ShopPurchase|Provides.Bonuses.Component[].LocalContext.Item"] = Ref(Item),
        ["ShopPurchase|Provides.Bonuses.Component[].LocalContext.Recipe"] = Ref("MiningRecipe"),
        ["ShopPurchase|Requirements[]<DungeonStatistic>.Data.Dungeon"] = Ref("Dungeon"),
        ["SkillNavigationOption|Requirements[]<FarmingRecipe>.Data.Recipe"] = Ref("FarmingRecipe"),
        ["SkillNavigationOption|Requirements[]<ItemStatistic>.Data.Item"] = Ref(Item),

        // ==== Currencies (GP, Slayer Coins, prayer points, …) ====
        // Costs: shown as an action's price.
        ["FarmingPlot|Costs.Currencies[].Currency"] = CurrencyCostOnce,
        ["FiremakingBonfire|Costs.Currencies[].Currency"] = CurrencyCost,
        ["ItemUpgrade|Costs.Currencies[].Currency"] = CurrencyCost,
        ["Prayer|Cost.Currency"] = CurrencyCost,
        ["Quest|Steps[].TasksInOrder[].Costs.Currencies[].Currency"] = CurrencyCostOnce,
        ["RanchingAnimal|PurchaseCosts.Currencies[].Currency"] = CurrencyCostOnce,
        ["RanchingLand|Costs.Currencies[].Currency"] = CurrencyCostOnce,
        ["ShopPurchase|Costs.Currencies[].Currency"] = CurrencyCost,
        ["SlayerMaster|BlockCost.Currency"] = CurrencyCost,
        ["SlayerMaster|RerollCost.Currency"] = CurrencyCost,
        // Income
        ["Enemy|Drops.FixedCurrencies[].Currency"] = CurrencyDrops,
        ["FiremakingRecipe|CurrencyReward.Currency"] = CurrencyDrops,
        ["ThievingRecipe|CurrencyReward.Currency"] = CurrencyDrops,
        ["Dungeon|Rewards.FixedCurrencies[].Currency"] = CurrencyRewards,
        ["Item|Capabilities.MelvorBase:Bury.CurrencyGain.Currency"] = CurrencyRewards,
        ["Quest|Rewards.Currencies[].Currency"] = CurrencyRewards,
        ["Quest|Rewards.Currency[].Currency"] = CurrencyRewards,
        ["SlayerMaster|RewardCurrency"] = CurrencyRewards,
        // Not acquisition/use
        ["AstrologyNode|Bonuses.Component[].LocalContext.Currency"] = Ref(Currency),
        ["Item|Capabilities.MelvorBase:Toolbelt.Bonuses.Component[].LocalContext.Currency"] = Ref(Currency),
        ["Item|Capabilities.MelvorBase:Toolbelt.ConsumesOn[]<ActionGainCurrency>.Data.Currency"] = Ref(Currency),
        // Selling is shown from Item.SellsFor directly.
        ["Item|SellsFor.Currency"] = Ref(Currency),
        ["LegacySkillNavigationOption|Requirements[]<CurrencyStatistic>.Data.Currency"] = Ref(Currency),
        ["MasteryGuildTask|Goal<ActionGainItemValue>.Data.Currency"] = Ref(Currency),
        ["MasteryGuildTask|Goal<CombatDamageEnemy>.Data.Conditions[]<TotalPrayerCostActive>.Data.PrayerCurrency"] = Ref(Currency),
        ["MasteryGuildTask|Goal<CombatEvadeAttacks>.Data.Conditions[]<TotalPrayerCostActive>.Data.PrayerCurrency"] = Ref(Currency),
        ["MasteryGuildTask|Goal<SpendPrayerCurrency>.Data.Currency"] = Ref(Currency),
        ["ShopNavigationOption|Currency"] = Ref(Currency),
        ["ShopNavigationOption|Requirements[]<CurrencyStatistic>.Data.Currency"] = Ref(Currency),
        ["SkillNavigationOption|Requirements[]<CurrencyStatistic>.Data.Currency"] = Ref(Currency),
    };
}
