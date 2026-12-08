using BookingApi.Dto.Notification;
using BookingApi.Dto.Validators;
using FluentValidation.TestHelper;

namespace BookingApi.Tests.Validators;

public class GetMyNotificationsValidatorTests
{
    private readonly GetMyNotificationsValidator _validator = new();

    private static GetMyNotificationsDto Dto(bool unreadOnly = false, int page = 1, int pageSize = 20) =>
        new(UnreadOnly: unreadOnly, Page: page, PageSize: pageSize);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Defaults_AreValid_WithOrWithoutUnreadOnly(bool unreadOnly)
    {
        _validator.TestValidate(Dto(unreadOnly: unreadOnly)).ShouldNotHaveAnyValidationErrors();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Page_BelowOne_IsInvalid(int page)
    {
        _validator.TestValidate(Dto(page: page)).ShouldHaveValidationErrorFor(x => x.Page);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public void PageSize_OutsideOneToOneHundred_IsInvalid(int pageSize)
    {
        _validator.TestValidate(Dto(pageSize: pageSize)).ShouldHaveValidationErrorFor(x => x.PageSize);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    public void PageSize_AtTheBounds_IsValid(int pageSize)
    {
        _validator.TestValidate(Dto(pageSize: pageSize)).ShouldNotHaveValidationErrorFor(x => x.PageSize);
    }
}
