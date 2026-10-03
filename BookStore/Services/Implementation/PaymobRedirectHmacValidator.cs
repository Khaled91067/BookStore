using BookStore.Services.Interfaces;
using Microsoft.AspNetCore.Http;
using System.Security.Cryptography;
using System.Text;

namespace BookStore.Services.Implementation
{
    /// <summary>
    /// Dedicated HMAC validator for Paymob's Transaction Response Callback (GET browser redirect query parameters).
    /// Conforms strictly to Paymob's canonical 20-field specification for Response (GET) callbacks.
    /// Excludes application-specific routing parameters (e.g. orderId) and the received signature (hmac).
    /// </summary>
    public class PaymobRedirectHmacValidator : IPaymobRedirectHmacValidator
    {
        private readonly IConfiguration _configuration;
        private readonly ILogger<PaymobRedirectHmacValidator> _logger;

        public PaymobRedirectHmacValidator(IConfiguration configuration, ILogger<PaymobRedirectHmacValidator> logger)
        {
            _configuration = configuration;
            _logger = logger;
        }

        public bool Validate(IQueryCollection query, string? receivedHmac)
        {
            if (query == null || string.IsNullOrWhiteSpace(receivedHmac))
            {
                _logger.LogWarning("Paymob redirect HMAC validation failed: null query or empty HMAC.");
                return false;
            }

            var calculatedHmac = CalculateHmac(query);
            if (string.IsNullOrEmpty(calculatedHmac))
                return false;

            var calculatedBytes = Encoding.UTF8.GetBytes(calculatedHmac);
            var receivedBytes = Encoding.UTF8.GetBytes(receivedHmac.Trim().ToLowerInvariant());

            if (calculatedBytes.Length != receivedBytes.Length)
            {
                _logger.LogWarning("Paymob redirect HMAC validation failed: HMAC length mismatch.");
                return false;
            }

            bool isValid = CryptographicOperations.FixedTimeEquals(calculatedBytes, receivedBytes);
            if (!isValid)
            {
                _logger.LogWarning("Paymob redirect HMAC validation failed: signature mismatch.");
            }

            return isValid;
        }

        public string CalculateHmac(IQueryCollection query)
        {
            ArgumentNullException.ThrowIfNull(query);

            var secret = _configuration["Paymob:Hmac"];
            if (string.IsNullOrWhiteSpace(secret))
            {
                _logger.LogError("Paymob HMAC secret 'Paymob:Hmac' is missing or empty.");
                return string.Empty;
            }

            var message = BuildConcatenatedString(query);
            var keyBytes = Encoding.UTF8.GetBytes(secret);
            var messageBytes = Encoding.UTF8.GetBytes(message);

            var hashBytes = HMACSHA512.HashData(keyBytes, messageBytes);
            return Convert.ToHexStringLower(hashBytes);
        }

        /// <summary>
        /// Concatenates the values of the canonical 20 keys documented by Paymob for Transaction Response (GET) callbacks.
        /// Excludes non-Paymob routing parameters (such as 'orderId') and the signature itself ('hmac').
        /// Resolves 'order_id' or 'order' for the Paymob order reference.
        /// </summary>
        public static string BuildConcatenatedString(IQueryCollection redirectQuery)
        {
            var orderString = !string.IsNullOrEmpty(redirectQuery["order_id"])
                ? redirectQuery["order_id"].ToString()
                : redirectQuery["order"].ToString();

            return string.Concat(
                redirectQuery["amount_cents"].ToString(),
                redirectQuery["created_at"].ToString(),
                redirectQuery["currency"].ToString(),
                redirectQuery["error_occured"].ToString(),
                redirectQuery["has_parent_transaction"].ToString(),
                redirectQuery["id"].ToString(),
                redirectQuery["integration_id"].ToString(),
                redirectQuery["is_3d_secure"].ToString(),
                redirectQuery["is_auth"].ToString(),
                redirectQuery["is_capture"].ToString(),
                redirectQuery["is_refunded"].ToString(),
                redirectQuery["is_standalone_payment"].ToString(),
                redirectQuery["is_voided"].ToString(),
                orderString,
                redirectQuery["owner"].ToString(),
                redirectQuery["pending"].ToString(),
                redirectQuery["source_data.pan"].ToString(),
                redirectQuery["source_data.sub_type"].ToString(),
                redirectQuery["source_data.type"].ToString(),
                redirectQuery["success"].ToString()
            );
        }
    }
}
