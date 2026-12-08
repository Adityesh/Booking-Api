using BookingApi.Dto;
using BookingApi.Dto.Notification;
using BookingApi.Helpers;
using BookingApi.Service;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BookingApi.Controllers;

[Route("api/[controller]")]
[ApiController]
[Authorize]
public class NotificationController(INotificationService notificationService) : ControllerBase
{
    [HttpGet("me")]
    [ProducesResponseType<PagedResult<NotificationResponseDto>>(StatusCodes.Status200OK, "application/json")]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    public async Task<IActionResult> GetMe([FromQuery] GetMyNotificationsDto dto, IValidator<GetMyNotificationsDto> validator, CancellationToken token)
    {
        var validationResult = await validator.ValidateAsync(dto, token);
        if (!validationResult.IsValid)
            return ValidationProblem(new ValidationProblemDetails(
                validationResult.ToDictionary()));

        var userId = User.GetUserId();
        var result = await notificationService.GetAllAsync(dto, userId, token);
        return Ok(result);
    }

    [HttpGet("me/unread-count")]
    [ProducesResponseType<UnreadCountDto>(StatusCodes.Status200OK, "application/json")]
    public async Task<IActionResult> GetUnreadCount(CancellationToken token)
    {
        var userId = User.GetUserId();
        var result = await notificationService.GetCountAsync(userId, token);
        return Ok(result);
    }

    [HttpPost("{id:int}/read")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<string>(StatusCodes.Status404NotFound, "text/plain")]
    public async Task<IActionResult> Read([FromRoute] int id, CancellationToken token)
    {
        var userId = User.GetUserId();
        var result = await notificationService.ReadNotificationAsync(id, userId, token);
        return result switch
        {
            ReadNotificationResult.NotFound => NotFound("Notification not found."),
            ReadNotificationResult.Success => NoContent(),
            _ => Problem()
        };
    }

    [HttpPost("read-all")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> ReadAll(CancellationToken token)
    {
        var userId = User.GetUserId();
        await notificationService.BulkReadNotificationsAsync(userId, token);
        return NoContent();
    }
}