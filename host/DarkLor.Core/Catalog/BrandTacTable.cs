namespace DarkLor.Core.Catalog;

public static class BrandTacTable
{
    public static string ForBrand(string brand) => brand.Equals("Xiaomi", StringComparison.OrdinalIgnoreCase) ? "35940105" : "35123456";
}
