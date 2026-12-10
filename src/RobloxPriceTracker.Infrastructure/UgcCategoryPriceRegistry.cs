namespace RobloxPriceTracker.Infrastructure;

/// <summary>
/// Reviewed paid-Limited buying limits, not live official price floors.
/// October 2026 creator-price observations reviewed 2026-12-10.
/// Missing categories/materials have no automatic buying limit.
/// </summary>
public static class UgcCategoryPriceRegistry
{
    public const string EvidencePeriod = "2026-10";
    public const string ReviewedOn = "2026-12-10";
    public const string EvidenceSource = "https://rbxinvest.com/articles/roblox-price-floor-ugc-limiteds";
    public const int Hat = 95, Hair = 65, Face = 95, Neck = 55, Shoulder = 55,
        Front = 55, Back = 140, Waist = 65, Emote = 50;

    public static int? StandardCeiling(int assetType) => assetType switch
    {
        8 => Hat, 41 => Hair, 42 => Face, 43 => Neck, 44 => Shoulder,
        45 => Front, 46 => Back, 47 => Waist, 61 => Emote, _ => null
    };

    public static int? SearchCeiling(string category) => StandardCeiling(category switch
    {
        "Hat" => 8, "Hair" => 41, "Face" => 42, "Neck" => 43, "Shoulder" => 44,
        "Front" => 45, "Back" => 46, "Waist" => 47, "Emote" => 61, _ => 0
    });

    // Existing local explicit caps may be stricter, never more permissive
    // than the independently reviewed built-in reference.
    public static int? EffectiveCeiling(int assetType, UgcCategoryBuyingPricePolicy.Configuration configured)
    {
        if (StandardCeiling(assetType) is not { } reference) return null;
        var limit = assetType switch
        {
            8 => configured.Hat, 41 => configured.Hair, 42 => configured.Face,
            43 => configured.Neck, 44 => configured.Shoulder, 45 => configured.Front,
            46 => configured.Back, 47 => configured.Waist, 61 => configured.Emote,
            _ => reference
        };
        return Math.Min(reference, limit);
    }
}
