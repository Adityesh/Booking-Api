using BookingApi.Controllers;
using BookingApi.Dto;
using BookingApi.Dto.Notification;
using BookingApi.Dto.Validators;
using BookingApi.Notifications.Data;
using BookingApi.Service;
using BookingApi.Tests.Helpers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;

namespace BookingApi.Tests.Controllers;

// Branching and status mapping only. [Authorize] and ownership through the real pipeline live in
// AuthorizationIntegrationTests / NotificationEndpointTests; the queries in NotificationServiceTests.
public class NotificationControllerTests
{
    private const int CallerId = 7;

    private readonly Mock<INotificationService> _mockService = new();
    private readonly NotificationController _controller;

    // The real validator: it has no dependencies, and its rules are tested in GetMyNotificationsValidatorTests.
    private readonly GetMyNotificationsValidator _validator = new();

    public NotificationControllerTests()
    {
        _controller = new NotificationController(_mockService.Object)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = AuthHelper.CreateUser("User", CallerId) }
            }
        };
    }

    // ---------- GET me ----------

    [Fact]
    public async Task GetMe_ValidQuery_ReturnsOkWithTheServicesPage()
    {
        var dto = new GetMyNotificationsDto(UnreadOnly: true, Page: 2, PageSize: 5);
        var page = new PagedResult<NotificationResponseDto>(2, 5, 6,
        [
            new NotificationResponseDto(Id: 1, Type: NotificationType.WaitlistEntryExpired, Message: "m",
                CreatedAt: DateTime.UtcNow, ReadAt: null)
        ]);
        _mockService
            .Setup(s => s.GetAllAsync(dto, CallerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(page);

        var result = await _controller.GetMe(dto, _validator, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Same(page, ok.Value);
    }

    [Fact]
    public async Task GetMe_InvalidQuery_Returns400ValidationProblem_AndNeverCallsTheService()
    {
        var result = await _controller.GetMe(new GetMyNotificationsDto(PageSize: 101), _validator,
            CancellationToken.None);

        var problem = Assert.IsAssignableFrom<ObjectResult>(result);
        Assert.Equal(400, problem.StatusCode);
        var details = Assert.IsType<ValidationProblemDetails>(problem.Value);
        Assert.Contains("PageSize", details.Errors.Keys);
        _mockService.Verify(
            s => s.GetAllAsync(It.IsAny<GetMyNotificationsDto>(), It.IsAny<int>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    // ---------- GET me/unread-count ----------

    [Fact]
    public async Task GetUnreadCount_ReturnsOkWithTheCallersCount()
    {
        var count = new UnreadCountDto(Count: 3);
        _mockService.Setup(s => s.GetCountAsync(CallerId, It.IsAny<CancellationToken>())).ReturnsAsync(count);

        var result = await _controller.GetUnreadCount(CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Same(count, ok.Value);
    }

    // ---------- POST {id}/read ----------

    [Fact]
    public async Task Read_Success_Returns204_ForTheCallersIdAndTheRouteId()
    {
        _mockService
            .Setup(s => s.ReadNotificationAsync(42, CallerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ReadNotificationResult.Success);

        var result = await _controller.Read(42, CancellationToken.None);

        Assert.IsType<NoContentResult>(result);
        _mockService.Verify(s => s.ReadNotificationAsync(42, CallerId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Read_NotFound_Returns404WithAMessage()
    {
        _mockService
            .Setup(s => s.ReadNotificationAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ReadNotificationResult.NotFound);

        var result = await _controller.Read(42, CancellationToken.None);

        var notFound = Assert.IsType<NotFoundObjectResult>(result);
        Assert.IsType<string>(notFound.Value);
    }

    // ---------- POST read-all ----------

    [Fact]
    public async Task ReadAll_Returns204_ForTheCaller()
    {
        _mockService
            .Setup(s => s.BulkReadNotificationsAsync(CallerId, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var result = await _controller.ReadAll(CancellationToken.None);

        Assert.IsType<NoContentResult>(result);
        _mockService.Verify(s => s.BulkReadNotificationsAsync(CallerId, It.IsAny<CancellationToken>()), Times.Once);
    }
}
