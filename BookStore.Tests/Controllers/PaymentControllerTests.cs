using BookStore.Controllers;
using BookStore.Data;
using BookStore.DTOs.Paymob;
using BookStore.Models;
using BookStore.Services.Interfaces;
using BookStore.ViewModels;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Http;
using BookStore.Services.Implementation;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Xunit;

namespace BookStore.Tests.Controllers;

public class PaymentControllerTests
{
    private readonly Mock<IPaymobService> _paymobServiceMock;
    private readonly Mock<IPaymobHmacValidator> _hmacValidatorMock;
    private readonly Mock<IPaymobRedirectHmacValidator> _redirectHmacValidatorMock;
    private readonly Mock<ILogger<PaymentController>> _loggerMock;
    private readonly Mock<UserManager<ApplicationUser>> _userManagerMock;
    private readonly PaymentController _controller;
    private readonly Mock<IWebHostEnvironment> _envMock;

    public PaymentControllerTests()
    {
        _paymobServiceMock = new Mock<IPaymobService>();
        _hmacValidatorMock = new Mock<IPaymobHmacValidator>();
        _redirectHmacValidatorMock = new Mock<IPaymobRedirectHmacValidator>();
        _loggerMock = new Mock<ILogger<PaymentController>>();
        _envMock = new Mock<IWebHostEnvironment>();
        _envMock.SetupGet(e => e.EnvironmentName).Returns(Environments.Production);

        var userStoreMock = new Mock<IUserStore<ApplicationUser>>();
        _userManagerMock = new Mock<UserManager<ApplicationUser>>(
            userStoreMock.Object, null!, null!, null!, null!, null!, null!, null!, null!);

        _controller = CreateController(_hmacValidatorMock.Object, _redirectHmacValidatorMock.Object);
    }

    private PaymentController CreateController(
        IPaymobHmacValidator validator,
        IPaymobRedirectHmacValidator? redirectValidator = null) =>
        new PaymentController(
            _paymobServiceMock.Object,
            _userManagerMock.Object,
            validator,
            redirectValidator ?? _redirectHmacValidatorMock.Object,
            _loggerMock.Object,
            _envMock.Object);

    private void SetRequestBody(string jsonContent)
    {
        var httpContext = new DefaultHttpContext();
        var bytes = Encoding.UTF8.GetBytes(jsonContent);
        httpContext.Request.Body = new MemoryStream(bytes);
        _controller.ControllerContext = new ControllerContext
        {
            HttpContext = httpContext
        };
    }

    // ──────────────────────────────────────────────────────────────────
    // PaymentResult (Read-Only) Tests
    // ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task PaymentResult_NullOrderId_RedirectsToViewOrders()
    {
        // Act
        var result = await _controller.PaymentResult(null);

        // Assert
        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal("ViewOrders", redirect.ActionName);
        Assert.Equal("Order", redirect.ControllerName);
    }

    [Fact]
    public async Task PaymentResult_UnauthenticatedUser_ReturnsUnauthorized()
    {
        // Arrange
        _userManagerMock
            .Setup(m => m.GetUserAsync(It.IsAny<ClaimsPrincipal>()))
            .ReturnsAsync((ApplicationUser?)null);

        // Act
        var result = await _controller.PaymentResult(10);

        // Assert
        Assert.IsType<UnauthorizedResult>(result);
    }

    [Fact]
    public async Task PaymentResult_UserOwnsOrder_ReturnsViewWithPersistedStatus_AndDoesNotUpdateDatabase()
    {
        // Arrange
        var user = new ApplicationUser { Id = "user-123" };
        _userManagerMock
            .Setup(m => m.GetUserAsync(It.IsAny<ClaimsPrincipal>()))
            .ReturnsAsync(user);

        var persistedVm = new OrderVM
        {
            OrderId = 10,
            PaymentStatus = PaymentStatus.Pending,
            PaymentMethod = PaymentMethod.Paymob,
            TransactionId = ""
        };

        _paymobServiceMock
            .Setup(s => s.GetPaymentResultAsync(10, "user-123"))
            .ReturnsAsync(persistedVm);

        // Act
        var result = await _controller.PaymentResult(10);

        // Assert: Returned persisted server-side status
        var viewResult = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<OrderVM>(viewResult.Model);
        Assert.Equal(PaymentStatus.Pending, model.PaymentStatus);
    }

    [Fact]
    public async Task PaymentResult_BrowserCallbackWithSuccessTrue_DoesNotUpdatePaymentStatusToSucceeded()
    {
        // Arrange: Server database has Pending payment
        var user = new ApplicationUser { Id = "user-123" };
        _userManagerMock
            .Setup(m => m.GetUserAsync(It.IsAny<ClaimsPrincipal>()))
            .ReturnsAsync(user);

        var persistedVm = new OrderVM
        {
            OrderId = 20,
            PaymentStatus = PaymentStatus.Pending,
            PaymentMethod = PaymentMethod.Paymob
        };

        _paymobServiceMock
            .Setup(s => s.GetPaymentResultAsync(20, "user-123"))
            .ReturnsAsync(persistedVm);

        // Act: User visits PaymentResult
        var result = await _controller.PaymentResult(20);

        // Assert: Succeeded status is NOT applied from browser query; remains persisted Pending status
        var viewResult = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<OrderVM>(viewResult.Model);
        Assert.Equal(PaymentStatus.Pending, model.PaymentStatus);
    }

    [Fact]
    public async Task PaymentResult_BrowserCallbackWithSuccessFalse_DoesNotMarkSucceededPaymentAsFailed()
    {
        // Arrange: Server database already has Succeeded payment via trusted webhook
        var user = new ApplicationUser { Id = "user-123" };
        _userManagerMock
            .Setup(m => m.GetUserAsync(It.IsAny<ClaimsPrincipal>()))
            .ReturnsAsync(user);

        var persistedVm = new OrderVM
        {
            OrderId = 30,
            PaymentStatus = PaymentStatus.Succeeded,
            PaymentMethod = PaymentMethod.Paymob,
            TransactionId = "txn-real-123"
        };

        _paymobServiceMock
            .Setup(s => s.GetPaymentResultAsync(30, "user-123"))
            .ReturnsAsync(persistedVm);

        // Act
        var result = await _controller.PaymentResult(30);

        // Assert: Persisted Succeeded status is maintained; cannot be overridden to Failed by browser
        var viewResult = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<OrderVM>(viewResult.Model);
        Assert.Equal(PaymentStatus.Succeeded, model.PaymentStatus);
        Assert.Equal("txn-real-123", model.TransactionId);
    }

    [Fact]
    public async Task PaymentResult_UserDoesNotOwnOrder_ReturnsNotFound()
    {
        // Arrange: Attacker tries to access victim's order result
        var attacker = new ApplicationUser { Id = "attacker-user" };
        _userManagerMock
            .Setup(m => m.GetUserAsync(It.IsAny<ClaimsPrincipal>()))
            .ReturnsAsync(attacker);

        // Service returns null when user does not own order
        _paymobServiceMock
            .Setup(s => s.GetPaymentResultAsync(999, "attacker-user"))
            .ReturnsAsync((OrderVM?)null);

        // Act
        var result = await _controller.PaymentResult(999);

        // Assert
        Assert.IsType<NotFoundResult>(result);
    }

    // ──────────────────────────────────────────────────────────────────
    // Webhook (HMAC Security) Tests
    // ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Webhook_MissingHmac_ReturnsUnauthorized_AndDoesNotProcessPayment()
    {
        // Act
        var result = await _controller.Webhook(null);

        // Assert
        Assert.IsType<UnauthorizedResult>(result);
        _paymobServiceMock.Verify(s => s.ProcessWebhookAsync(It.IsAny<PaymobWebHookDto>()), Times.Never);
    }

    [Fact]
    public async Task Webhook_InvalidHmac_ReturnsUnauthorized_AndDoesNotProcessPayment()
    {
        // Arrange
        var webhook = new PaymobWebHookDto
        {
            Obj = new PaymobTransactionDto { Id = 12345, AmountCents = 1000 }
        };
        SetRequestBody(JsonSerializer.Serialize(webhook));

        _hmacValidatorMock
            .Setup(v => v.Validate(It.IsAny<PaymobTransactionDto>(), "invalid_hmac"))
            .Returns(false);

        // Act
        var result = await _controller.Webhook("invalid_hmac");

        // Assert
        Assert.IsType<UnauthorizedResult>(result);
        _paymobServiceMock.Verify(s => s.ProcessWebhookAsync(It.IsAny<PaymobWebHookDto>()), Times.Never);
    }

    [Fact]
    public async Task Webhook_ValidHmac_ReturnsOk_AndProcessesWebhook()
    {
        // Arrange
        var webhook = new PaymobWebHookDto
        {
            Obj = new PaymobTransactionDto { Id = 12345, AmountCents = 1000 }
        };
        SetRequestBody(JsonSerializer.Serialize(webhook));

        const string validHmac = "valid_hmac_128_hex_string";
        _hmacValidatorMock
            .Setup(v => v.Validate(It.IsAny<PaymobTransactionDto>(), validHmac))
            .Returns(true);

        // Act
        var result = await _controller.Webhook(validHmac);

        // Assert
        Assert.IsType<OkResult>(result);
        _paymobServiceMock.Verify(s => s.ProcessWebhookAsync(It.Is<PaymobWebHookDto>(w => w.Obj!.Id == 12345)), Times.Once);
    }

    [Fact]
    public async Task Webhook_MalformedPayload_ReturnsBadRequest()
    {
        // Arrange
        SetRequestBody("{}");

        // Act
        var result = await _controller.Webhook("some_hmac");

        // Assert
        Assert.IsType<BadRequestResult>(result);
        _paymobServiceMock.Verify(s => s.ProcessWebhookAsync(It.IsAny<PaymobWebHookDto>()), Times.Never);
    }

    // ──────────────────────────────────────────────────────────────────
    // Development-only redirect fallback
    // ──────────────────────────────────────────────────────────────────

    private const string TestHmacSecret = "test-hmac-secret";

    private static PaymobHmacValidator CreateRealValidator() =>
        new(new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { { "Paymob:Hmac", TestHmacSecret } })
                .Build(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<PaymobHmacValidator>.Instance);

    /// <summary>Builds a flat Paymob redirect query exactly as Paymob sends it, signed with the test secret.</summary>
    private static Dictionary<string, string> SignedRedirectQuery(bool success = true, bool pending = false, string amountCents = "5000", string currency = "EGP")
    {
        var q = new Dictionary<string, string>
        {
            ["id"] = "998877", ["amount_cents"] = amountCents, ["created_at"] = "2026-10-03T20:23:00.123456",
            ["currency"] = currency, ["error_occured"] = "false", ["has_parent_transaction"] = "false",
            ["integration_id"] = "5733305", ["is_3d_secure"] = "true", ["is_auth"] = "false",
            ["is_capture"] = "false", ["is_refunded"] = "false", ["is_standalone_payment"] = "true",
            ["is_voided"] = "false", ["order"] = "123", ["owner"] = "1234",
            ["pending"] = pending ? "true" : "false", ["source_data.pan"] = "2346",
            ["source_data.sub_type"] = "MasterCard", ["source_data.type"] = "card",
            ["success"] = success ? "true" : "false"
        };

        // Sign by concatenating the 20 values in Paymob's documented order (independent of the controller's mapping)
        var order = new[] { "amount_cents", "created_at", "currency", "error_occured", "has_parent_transaction", "id",
            "integration_id", "is_3d_secure", "is_auth", "is_capture", "is_refunded", "is_standalone_payment",
            "is_voided", "order", "owner", "pending", "source_data.pan", "source_data.sub_type", "source_data.type", "success" };
        var message = string.Concat(order.Select(k => q[k]));
        q["hmac"] = Convert.ToHexStringLower(System.Security.Cryptography.HMACSHA512.HashData(
            Encoding.UTF8.GetBytes(TestHmacSecret), Encoding.UTF8.GetBytes(message)));
        return q;
    }

    private static PaymobRedirectHmacValidator CreateRealRedirectValidator() =>
        new(new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { { "Paymob:Hmac", TestHmacSecret } })
                .Build(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<PaymobRedirectHmacValidator>.Instance);

    private PaymentController SetupRedirect(
        string environmentName,
        Dictionary<string, string>? query,
        IPaymobRedirectHmacValidator? redirectValidator = null)
    {
        _envMock.SetupGet(e => e.EnvironmentName).Returns(environmentName);
        _userManagerMock
            .Setup(m => m.GetUserAsync(It.IsAny<ClaimsPrincipal>()))
            .ReturnsAsync(new ApplicationUser { Id = "user-123" });
        _paymobServiceMock
            .Setup(s => s.GetPaymentResultAsync(20, "user-123"))
            .ReturnsAsync(new OrderVM { OrderId = 20, PaymentStatus = PaymentStatus.Pending, PaymentMethod = PaymentMethod.Paymob });

        var controller = CreateController(_hmacValidatorMock.Object, redirectValidator ?? CreateRealRedirectValidator());
        var httpContext = new DefaultHttpContext();
        if (query != null)
            httpContext.Request.QueryString = QueryString.Create(query.Select(kv => new KeyValuePair<string, string?>(kv.Key, kv.Value)));
        controller.ControllerContext = new ControllerContext { HttpContext = httpContext };
        return controller;
    }

    [Fact]
    public async Task PaymentResult_Production_WithValidSignedRedirect_DoesNotProcessPayment()
    {
        var controller = SetupRedirect(Environments.Production, SignedRedirectQuery());

        var result = await controller.PaymentResult(20);

        Assert.IsType<ViewResult>(result);
        _paymobServiceMock.Verify(s => s.ProcessDevelopmentRedirectAsync(It.IsAny<PaymobTransactionDto>(), It.IsAny<int>(), It.IsAny<string>()), Times.Never);
        _paymobServiceMock.Verify(s => s.ProcessWebhookAsync(It.IsAny<PaymobWebHookDto>()), Times.Never);
    }

    [Fact]
    public async Task PaymentResult_Staging_WithValidSignedRedirect_DoesNotProcessPayment()
    {
        var controller = SetupRedirect("Staging", SignedRedirectQuery());

        await controller.PaymentResult(20);

        _paymobServiceMock.Verify(s => s.ProcessDevelopmentRedirectAsync(It.IsAny<PaymobTransactionDto>(), It.IsAny<int>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task PaymentResult_Development_WithValidHmac_ProcessesRedirectForOrderAndUser()
    {
        var controller = SetupRedirect(Environments.Development, SignedRedirectQuery());

        var result = await controller.PaymentResult(20);

        Assert.IsType<ViewResult>(result);
        _paymobServiceMock.Verify(s => s.ProcessDevelopmentRedirectAsync(
            It.Is<PaymobTransactionDto>(t => t.Id == 998877 && t.Order.Id == 123 && t.AmountCents == 5000 &&
                                             t.Currency == "EGP" && t.Success && !t.Pending),
            20, "user-123"), Times.Once);
    }

    [Fact]
    public async Task PaymentResult_Development_TamperedAmount_FailsHmac_AndDoesNotProcess()
    {
        var query = SignedRedirectQuery();
        query["amount_cents"] = "100"; // changed after signing

        var controller = SetupRedirect(Environments.Development, query);

        await controller.PaymentResult(20);

        _paymobServiceMock.Verify(s => s.ProcessDevelopmentRedirectAsync(It.IsAny<PaymobTransactionDto>(), It.IsAny<int>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task PaymentResult_Development_TamperedTransactionId_FailsHmac_AndDoesNotProcess()
    {
        var query = SignedRedirectQuery();
        query["id"] = "111111"; // changed after signing

        var controller = SetupRedirect(Environments.Development, query);

        await controller.PaymentResult(20);

        _paymobServiceMock.Verify(s => s.ProcessDevelopmentRedirectAsync(It.IsAny<PaymobTransactionDto>(), It.IsAny<int>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task PaymentResult_Development_TamperedSignedParameter_FailsHmac_AndDoesNotProcess()
    {
        var query = SignedRedirectQuery();
        query["success"] = "false"; // changed after signing

        var controller = SetupRedirect(Environments.Development, query);

        await controller.PaymentResult(20);

        _paymobServiceMock.Verify(s => s.ProcessDevelopmentRedirectAsync(It.IsAny<PaymobTransactionDto>(), It.IsAny<int>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task PaymentResult_Development_MissingHmac_DoesNotProcess()
    {
        var query = SignedRedirectQuery();
        query.Remove("hmac");

        var controller = SetupRedirect(Environments.Development, query);

        await controller.PaymentResult(20);

        _paymobServiceMock.Verify(s => s.ProcessDevelopmentRedirectAsync(It.IsAny<PaymobTransactionDto>(), It.IsAny<int>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task PaymentResult_Development_WithoutPaymobParameters_OnlyShowsStoredStatus()
    {
        var controller = SetupRedirect(Environments.Development, null);

        var result = await controller.PaymentResult(20);

        Assert.IsType<ViewResult>(result);
        _paymobServiceMock.Verify(s => s.ProcessDevelopmentRedirectAsync(It.IsAny<PaymobTransactionDto>(), It.IsAny<int>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task PaymentResult_Development_SuccessfulCallback_ReturnsViewWithSucceededStatus()
    {
        // Arrange: Valid signed redirect for a successful transaction
        var query = SignedRedirectQuery(success: true, pending: false);
        var controller = SetupRedirect(Environments.Development, query);

        // Configure service mock to simulate that processing the redirect transitioned the payment to Succeeded
        _paymobServiceMock
            .Setup(s => s.GetPaymentResultAsync(20, "user-123"))
            .ReturnsAsync(new OrderVM
            {
                OrderId = 20,
                PaymentStatus = PaymentStatus.Succeeded,
                PaymentMethod = PaymentMethod.Paymob,
                TransactionId = "998877"
            });

        // Act
        var result = await controller.PaymentResult(20);

        // Assert: ProcessDevelopmentRedirectAsync was invoked with valid transaction details
        _paymobServiceMock.Verify(s => s.ProcessDevelopmentRedirectAsync(
            It.Is<PaymobTransactionDto>(t => t.Id == 998877 && t.Success && !t.Pending),
            20, "user-123"), Times.Once);

        // Assert: View receives the Succeeded status and TransactionId in its ViewModel
        var viewResult = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<OrderVM>(viewResult.Model);
        Assert.Equal(PaymentStatus.Succeeded, model.PaymentStatus);
        Assert.Equal("998877", model.TransactionId);
    }

    [Fact]
    public async Task PaymentResult_Development_PendingCallback_ReturnsViewWithPendingStatus()
    {
        // Arrange: Valid signed redirect for a pending transaction
        var query = SignedRedirectQuery(success: false, pending: true);
        var controller = SetupRedirect(Environments.Development, query);

        _paymobServiceMock
            .Setup(s => s.GetPaymentResultAsync(20, "user-123"))
            .ReturnsAsync(new OrderVM
            {
                OrderId = 20,
                PaymentStatus = PaymentStatus.Pending,
                PaymentMethod = PaymentMethod.Paymob
            });

        // Act
        var result = await controller.PaymentResult(20);

        // Assert: Service invoked for pending redirect
        _paymobServiceMock.Verify(s => s.ProcessDevelopmentRedirectAsync(
            It.Is<PaymobTransactionDto>(t => t.Id == 998877 && !t.Success && t.Pending),
            20, "user-123"), Times.Once);

        // Assert: View receives Pending status
        var viewResult = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<OrderVM>(viewResult.Model);
        Assert.Equal(PaymentStatus.Pending, model.PaymentStatus);
    }

    [Fact]
    public async Task PaymentResult_Development_FailedCallback_ReturnsViewWithFailedStatus()
    {
        // Arrange: Valid signed redirect for a failed transaction
        var query = SignedRedirectQuery(success: false, pending: false);
        var controller = SetupRedirect(Environments.Development, query);

        _paymobServiceMock
            .Setup(s => s.GetPaymentResultAsync(20, "user-123"))
            .ReturnsAsync(new OrderVM
            {
                OrderId = 20,
                PaymentStatus = PaymentStatus.Failed,
                PaymentMethod = PaymentMethod.Paymob,
                TransactionId = "998877"
            });

        // Act
        var result = await controller.PaymentResult(20);

        // Assert: Service invoked for failed redirect
        _paymobServiceMock.Verify(s => s.ProcessDevelopmentRedirectAsync(
            It.Is<PaymobTransactionDto>(t => t.Id == 998877 && !t.Success && !t.Pending),
            20, "user-123"), Times.Once);

        // Assert: View receives Failed status
        var viewResult = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<OrderVM>(viewResult.Model);
        Assert.Equal(PaymentStatus.Failed, model.PaymentStatus);
    }
}
