namespace BookStore.Services
{
    /// <summary>
    /// Shared cache-key constants used across services to keep
    /// invalidation in sync.
    /// </summary>
    public static class CacheKeys
    {
        public const string HomeData = "Home_Data";
        public const string CategoriesAll = "Categories_All";
        public const string AuthorsAll = "Authors_All";
    }
}
