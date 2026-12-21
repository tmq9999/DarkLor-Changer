using DarkLor.Core.Profiles;

namespace DarkLor.Core.Catalog;

public static class BrandTacTable
{
    public static string ForBrand(string brand) => TelecomNumberingTables.ResolveTac(brand, null, null);
}
