using BookStore.Services.Implementation;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Primitives;
using Xunit;

namespace BookStore.Tests.Services;

public class PaymobRedirectHmacValidatorTests
{
    private const string TestSecret = "test_hmac_secret_key_1234567890";

    private PaymobRedirectHmacValidator CreateValidator(string? secret = TestSecret)
    {
        var inMemorySettings = new Dictionary<string, string?>();
        if (secret != null)
        {
            inMemorySettings["Paymob:Hmac"] = secret;
        }

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(inMemorySettings)
            .Build();

        return new PaymobRedirectHmacValidator(config, NullLogger<PaymobRedirectHmacValidator>.Instance);
    }

    private static QueryCollection CreateCanonicalRedirectQuery(
        string amountCents = "50000",
        string id = "316004",
        string order = "378804",
        string? orderId = null,
        bool success = true,
        bool pending = false)
    {
        var dict = new Dictionary<string, StringValues>
        {
            ["amount_cents"] = amountCents,
            ["created_at"] = "2024-06-25T15:16:25.910710+04:00",
            ["currency"] = "EGP",
            ["error_occured"] = "false",
            ["has_parent_transaction"] = "false",
            ["id"] = id,
            ["integration_id"] = "2936",
            ["is_3d_secure"] = "true",
            ["is_auth"] = "false",
            ["is_capture"] = "false",
            ["is_refunded"] = "false",
            ["is_standalone_payment"] = "true",
            ["is_voided"] = "false",
            ["order"] = order,
            ["owner"] = "211",
            ["pending"] = pending ? "true" : "false",
            ["source_data.pan"] = "2346",
            ["source_data.sub_type"] = "MasterCard",
            ["source_data.type"] = "card",
            ["success"] = success ? "true" : "false"
        };

        if (orderId != null)
        {
            dict["orderId"] = orderId; // Non-Paymob application routing parameter
        }

        return new QueryCollection(dict);
    }

    [Fact]
    public void Validate_ValidRedirectQueryAndHmac_ReturnsTrue()
    {
        var validator = CreateValidator();
        var query = CreateCanonicalRedirectQuery();
        var calculatedHmac = validator.CalculateHmac(query);

        var isValid = validator.Validate(query, calculatedHmac);

        Assert.True(isValid);
        Assert.Equal(128, calculatedHmac.Length);
    }

    [Fact]
    public void Validate_InvalidHmac_ReturnsFalse()
    {
        var validator = CreateValidator();
        var query = CreateCanonicalRedirectQuery();
        var fakeHmac = new string('f', 128);

        Assert.False(validator.Validate(query, fakeHmac));
    }

    [Fact]
    public void Validate_MissingOrEmptyHmac_ReturnsFalse()
    {
        var validator = CreateValidator();
        var query = CreateCanonicalRedirectQuery();

        Assert.False(validator.Validate(query, null));
        Assert.False(validator.Validate(query, ""));
        Assert.False(validator.Validate(query, "   "));
    }

    [Fact]
    public void Validate_MissingSecret_ReturnsFalseSafely()
    {
        var validator = CreateValidator(secret: null);
        var query = CreateCanonicalRedirectQuery();

        Assert.False(validator.Validate(query, "some_hmac"));
        Assert.Equal(string.Empty, validator.CalculateHmac(query));
    }

    [Fact]
    public void Validate_TamperedAmount_ReturnsFalse()
    {
        var validator = CreateValidator();
        var originalQuery = CreateCanonicalRedirectQuery(amountCents: "50000");
        var originalHmac = validator.CalculateHmac(originalQuery);

        var tamperedQuery = CreateCanonicalRedirectQuery(amountCents: "100");

        Assert.False(validator.Validate(tamperedQuery, originalHmac));
    }

    [Fact]
    public void Validate_TamperedTransactionId_ReturnsFalse()
    {
        var validator = CreateValidator();
        var originalQuery = CreateCanonicalRedirectQuery(id: "316004");
        var originalHmac = validator.CalculateHmac(originalQuery);

        var tamperedQuery = CreateCanonicalRedirectQuery(id: "999999");

        Assert.False(validator.Validate(tamperedQuery, originalHmac));
    }

    [Fact]
    public void Validate_TamperedSignedParameter_ReturnsFalse()
    {
        var validator = CreateValidator();
        var originalQuery = CreateCanonicalRedirectQuery(success: true);
        var originalHmac = validator.CalculateHmac(originalQuery);

        var tamperedQuery = CreateCanonicalRedirectQuery(success: false);

        Assert.False(validator.Validate(tamperedQuery, originalHmac));
    }

    [Fact]
    public void Validate_ApplicationSpecificOrderId_IsNotPartOfSignedPayload()
    {
        var validator = CreateValidator();

        // Query without orderId
        var queryWithoutOrderId = CreateCanonicalRedirectQuery(orderId: null);
        var hmac = validator.CalculateHmac(queryWithoutOrderId);

        // Query with application-specific orderId=22 appended
        var queryWithOrderId = CreateCanonicalRedirectQuery(orderId: "22");

        // The HMAC calculated with and without application-specific orderId must be identical
        // because orderId is NOT part of Paymob's 20 signed canonical parameters
        var hmacWithOrderId = validator.CalculateHmac(queryWithOrderId);

        Assert.Equal(hmac, hmacWithOrderId);
        Assert.True(validator.Validate(queryWithOrderId, hmac));
    }

    [Fact]
    public void Validate_OrderIdParameterVariation_SupportsBothOrderAndOrderId()
    {
        var validator = CreateValidator();

        // 1. Using 'order'
        var queryWithOrder = new QueryCollection(new Dictionary<string, StringValues>
        {
            ["amount_cents"] = "50000",
            ["created_at"] = "2024-06-25T15:16:25.910710+04:00",
            ["currency"] = "EGP",
            ["error_occured"] = "false",
            ["has_parent_transaction"] = "false",
            ["id"] = "316004",
            ["integration_id"] = "2936",
            ["is_3d_secure"] = "true",
            ["is_auth"] = "false",
            ["is_capture"] = "false",
            ["is_refunded"] = "false",
            ["is_standalone_payment"] = "true",
            ["is_voided"] = "false",
            ["order"] = "378804",
            ["owner"] = "211",
            ["pending"] = "false",
            ["source_data.pan"] = "2346",
            ["source_data.sub_type"] = "MasterCard",
            ["source_data.type"] = "card",
            ["success"] = "true"
        });

        // 2. Using 'order_id'
        var queryWithOrderId = new QueryCollection(new Dictionary<string, StringValues>
        {
            ["amount_cents"] = "50000",
            ["created_at"] = "2024-06-25T15:16:25.910710+04:00",
            ["currency"] = "EGP",
            ["error_occured"] = "false",
            ["has_parent_transaction"] = "false",
            ["id"] = "316004",
            ["integration_id"] = "2936",
            ["is_3d_secure"] = "true",
            ["is_auth"] = "false",
            ["is_capture"] = "false",
            ["is_refunded"] = "false",
            ["is_standalone_payment"] = "true",
            ["is_voided"] = "false",
            ["order_id"] = "378804",
            ["owner"] = "211",
            ["pending"] = "false",
            ["source_data.pan"] = "2346",
            ["source_data.sub_type"] = "MasterCard",
            ["source_data.type"] = "card",
            ["success"] = "true"
        });

        var hmac1 = validator.CalculateHmac(queryWithOrder);
        var hmac2 = validator.CalculateHmac(queryWithOrderId);

        Assert.Equal(hmac1, hmac2);
        Assert.True(validator.Validate(queryWithOrder, hmac1));
        Assert.True(validator.Validate(queryWithOrderId, hmac2));
    }
}
