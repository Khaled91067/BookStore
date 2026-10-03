using BookStore.DTOs.Paymob;

namespace BookStore.Services.Interfaces
{
    public interface IPaymobHmacValidator
    {
        bool Validate(PaymobTransactionDto transaction, string? receivedHmac);
        string CalculateHmac(PaymobTransactionDto transaction);
    }
}
