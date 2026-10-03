using BookStore.DTOs.Paymob;
using BookStore.ViewModels;

namespace BookStore.Services.Interfaces
{
    public interface IPaymobService
    {
        Task<string> CreateIntentionAsync(int orderId, string userId);

        Task ProcessWebhookAsync(PaymobWebHookDto webhook);

        /// <summary>Development-only: processes a pre-verified Paymob browser redirect using the same rules as the webhook.</summary>
        Task ProcessDevelopmentRedirectAsync(PaymobTransactionDto transaction, int orderId, string userId);


        Task<OrderVM?> GetPaymentResultAsync(int orderId, string userId);
    }
}
