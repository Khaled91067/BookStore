using BookStore.DTOs.Paymob;
using BookStore.Services.Interfaces;
using System.Security.Cryptography;
using System.Text;

namespace BookStore.Services.Implementation
{
    public class PaymobHmacValidator : IPaymobHmacValidator
    {
        private readonly IConfiguration _configuration;
        private readonly ILogger<PaymobHmacValidator> _logger;

        public PaymobHmacValidator(IConfiguration configuration, ILogger<PaymobHmacValidator> logger)
        {
            _configuration = configuration;
            _logger = logger;
        }

        public bool Validate(PaymobTransactionDto transaction, string? receivedHmac)
        {
            if (transaction == null || string.IsNullOrWhiteSpace(receivedHmac))
            {
                _logger.LogWarning("Paymob HMAC validation failed: null transaction or empty HMAC.");
                return false;
            }

            var calculatedHmac = CalculateHmac(transaction);
            if (string.IsNullOrEmpty(calculatedHmac))
                return false;

            var calculatedBytes = Encoding.UTF8.GetBytes(calculatedHmac);
            var receivedBytes = Encoding.UTF8.GetBytes(receivedHmac.Trim().ToLowerInvariant());

            if (calculatedBytes.Length != receivedBytes.Length)
            {
                _logger.LogWarning("Paymob HMAC validation failed: HMAC length mismatch.");
                return false;
            }

            bool isValid = CryptographicOperations.FixedTimeEquals(calculatedBytes, receivedBytes);
            if (!isValid)
            {
                _logger.LogWarning("Paymob HMAC validation failed: signature mismatch.");
            }

            return isValid;
        }

        public string CalculateHmac(PaymobTransactionDto transaction)
        {
            ArgumentNullException.ThrowIfNull(transaction);

            var secret = _configuration["Paymob:Hmac"];
            if (string.IsNullOrWhiteSpace(secret))
            {
                _logger.LogError("Paymob HMAC secret 'Paymob:Hmac' is missing or empty.");
                return string.Empty;
            }

            var message = BuildConcatenatedString(transaction);
            var keyBytes = Encoding.UTF8.GetBytes(secret);
            var messageBytes = Encoding.UTF8.GetBytes(message);

            var hashBytes = HMACSHA512.HashData(keyBytes, messageBytes);
            return Convert.ToHexStringLower(hashBytes);
        }

        private static string BuildConcatenatedString(PaymobTransactionDto txn)
        {
            // Paymob official 20-field sequence (HMAC-SHA512)
            return string.Concat(
                txn.AmountCents,
                txn.CreatedAt,
                txn.Currency,
                FormatBool(txn.ErrorOccured),
                FormatBool(txn.HasParentTransaction),
                txn.Id,
                txn.IntegrationId,
                FormatBool(txn.Is3dSecure),
                FormatBool(txn.IsAuth),
                FormatBool(txn.IsCapture),
                FormatBool(txn.IsRefunded),
                FormatBool(txn.IsStandalonePayment),
                FormatBool(txn.IsVoided),
                txn.Order?.Id,
                txn.Owner,
                FormatBool(txn.Pending),
                txn.SourceData?.Pan,
                txn.SourceData?.SubType,
                txn.SourceData?.Type,
                FormatBool(txn.Success)
            );
        }

        private static string FormatBool(bool value) => value ? "true" : "false";
    }
}
