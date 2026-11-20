using DormFix.Application.Interfaces;
using DormFix.Application.Services;
using FluentAssertions;
using Moq;
using Xunit;

namespace DormFix.UnitTests.Application.Residents;

public sealed class ResidentCredentialServiceTests
{
    [Fact]
    public void CreateInitialCredential_generates_random_password_and_persists_only_hasher_output()
    {
        var hasher = new Mock<IPasswordHasher>(MockBehavior.Strict);
        string? hashedInput = null;
        hasher.Setup(item => item.HashPassword(It.IsAny<string>()))
            .Callback<string>(password => hashedInput = password)
            .Returns("salt:100000:derived-hash");
        var service = new ResidentCredentialService(hasher.Object);

        var first = service.CreateInitialCredential();
        var second = service.CreateInitialCredential();

        first.TemporaryPassword.Should().MatchRegex("^[A-Za-z0-9_-]{24}$");
        first.TemporaryPassword.Should().NotBe(second.TemporaryPassword);
        first.PasswordHash.Should().Be("salt:100000:derived-hash");
        hashedInput.Should().Be(second.TemporaryPassword);
        first.PasswordHash.Should().NotContain(first.TemporaryPassword);
        hasher.Verify(item => item.HashPassword(It.IsAny<string>()), Times.Exactly(2));
    }
}
