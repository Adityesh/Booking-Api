using BookingApi.Dto.Notification;
using FluentValidation;

namespace BookingApi.Dto.Validators;

public class GetMyNotificationsValidator : AbstractValidator<GetMyNotificationsDto>
{
    public GetMyNotificationsValidator()
    {
        RuleFor(x => x.Page)
            .GreaterThanOrEqualTo(1)
            .WithMessage("Page number must be greater than 0");

        RuleFor(x => x.PageSize)
            .InclusiveBetween(1, 100)
            .WithMessage("Page size must be in between 1 and 100");
        
    }
}