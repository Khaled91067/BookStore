using BookStore.DTOs.Paymob;
using BookStore.Services.Implementation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BookStore.Tests.Services;

public class PaymobHmacValidatorTests
{
    private const string TestSecret = "test_hmac_secret_key_1234567890";

    private PaymobHmacValidator CreateValidator(string? secret = TestSecret)
    {
        var inMemorySettings = new Dictionary<string, string?>();
        if (secret != null)
        {
            inMemorySettings["Paymob:Hmac"] = secret;
        }

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(inMemorySettings)
            .Build();

        return new PaymobHmacValidator(config, NullLogger<PaymobHmacValidator>.Instance);
    }

    private PaymobTransactionDto CreateSampleTransaction()
    {
        return new PaymobTransactionDto
        {
            Id = 1234567,
            AmountCents = 15000,
            Success = true,
            Pending = false,
            CreatedAt = "2026-06-01T12:00:00",
            Currency = "EGP",
            ErrorOccured = false,
            HasParentTransaction = false,
            IntegrationId = 45678,
            Is3dSecure = true,
            IsAuth = false,
            IsCapture = false,
            IsRefunded = false,
            IsStandalonePayment = true,
            IsVoided = false,
            Order = new PaymobOrderDto { Id = 987654 },
            Owner = 888,
            SourceData = new PaymobSourceDataDto
            {
                Pan = "2346",
                SubType = "MasterCard",
                Type = "card"
            }
        };
    }

    [Fact]
    public void Validate_ValidPayloadAndHmac_MatchesIndependentKnownVector()
    {
        // Arrange
        // Known independent HMAC-SHA512 test vector computed with secret 'test_hmac_secret_key_1234567890'
        // and exact 20-field string: '150002026-06-01T12:00:00EGPfalsefalse123456745678truefalsefalsefalsetruefalse987654888false2346MasterCardcardtrue'
        const string expectedHmac = "387ecad119625c902f59a1b92c79efa3030f26409f6739cedcce49c441967ccba106704e627b516557079f098abaf4c8314fd6931d071d4c9ca820abdbf4742e";

        var validator = CreateValidator();
        var txn = CreateSampleTransaction();

        // Act
        var calculatedHmac = validator.CalculateHmac(txn);
        var isValid = validator.Validate(txn, expectedHmac);

        // Assert
        Assert.Equal(expectedHmac, calculatedHmac);
        Assert.True(isValid);
        Assert.Equal(128, calculatedHmac.Length);
    }

    [Fact]
    public void Validate_InvalidHmac_ReturnsFalse()
    {
        // Arrange
        var validator = CreateValidator();
        var txn = CreateSampleTransaction();
        var fakeHmac = new string('a', 128);

        // Act & Assert
        Assert.False(validator.Validate(txn, fakeHmac));
    }

    [Fact]
    public void Validate_TamperedAmount_ReturnsFalse()
    {
        // Arrange
        var validator = CreateValidator();
        var txn = CreateSampleTransaction();
        var originalHmac = validator.CalculateHmac(txn);

        // Tamper amount
        txn.AmountCents = 999999;

        // Act & Assert
        Assert.False(validator.Validate(txn, originalHmac));
    }

    [Fact]
    public void Validate_TamperedTransactionId_ReturnsFalse()
    {
        // Arrange
        var validator = CreateValidator();
        var txn = CreateSampleTransaction();
        var originalHmac = validator.CalculateHmac(txn);

        // Tamper transaction ID (obj.id)
        txn.Id = 9999999;

        // Act & Assert
        Assert.False(validator.Validate(txn, originalHmac));
    }

    [Fact]
    public void Validate_TamperedOrderId_ReturnsFalse()
    {
        // Arrange
        var validator = CreateValidator();
        var txn = CreateSampleTransaction();
        var originalHmac = validator.CalculateHmac(txn);

        // Tamper order ID (order.id)
        txn.Order = new PaymobOrderDto { Id = 111111 };

        // Act & Assert
        Assert.False(validator.Validate(txn, originalHmac));
    }

    [Fact]
    public void Validate_MissingOrEmptyHmac_ReturnsFalse()
    {
        // Arrange
        var validator = CreateValidator();
        var txn = CreateSampleTransaction();

        // Act & Assert
        Assert.False(validator.Validate(txn, null));
        Assert.False(validator.Validate(txn, ""));
        Assert.False(validator.Validate(txn, "   "));
    }

    [Fact]
    public void Validate_MissingSecret_ReturnsFalseSafely()
    {
        // Arrange: Validator without configured secret
        var validator = CreateValidator(secret: null);
        var txn = CreateSampleTransaction();

        // Act & Assert
        Assert.False(validator.Validate(txn, "some_hmac"));
        Assert.Equal(string.Empty, validator.CalculateHmac(txn));
    }
}
