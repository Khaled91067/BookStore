using Microsoft.AspNetCore.Http;

namespace BookStore.Services.Interfaces
{
    public interface IPaymobRedirectHmacValidator
    {
        bool Validate(IQueryCollection query, string? receivedHmac);
        string CalculateHmac(IQueryCollection query);
    }
}
