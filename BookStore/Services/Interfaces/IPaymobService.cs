using BookStore.DTOs.Paymob;
using BookStore.ViewModels;

namespace BookStore.Services.Interfaces
{
    public interface IPaymobService
    {
        Task<string> CreateIntentionAsync(int orderId, string userId);

        Task ProcessWebhookAsync(PaymobWebHookDto webhook);



        Task<OrderVM?> GetPaymentResultAsync(int orderId, string userId);
    }
}
