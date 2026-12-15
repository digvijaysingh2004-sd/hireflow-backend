using System.Net;
using BuildingBlocks.Infrastructure.Security;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Moq;
using Xunit;

namespace HireFlow.Identity.UnitTests;

public class SecurityConfigurationTests
{
    private static IConfiguration Config(string key, string? value) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [key] = value }).Build();

    private static IHostEnvironment Env(string name) => Mock.Of<IHostEnvironment>(e => e.EnvironmentName == name);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("too-short")]
    [InlineData("hireflow_super_secret_and_long_enough_to_pass_the_length_check")]
    public void SigningKey_OutsideDevelopment_MustBePrivateAndLong(string? key) =>
        FluentActions.Invoking(() => JwtSigningKey.Resolve(Config("Jwt:SigningKey", key), Env("Production")))
            .Should().Throw<InvalidOperationException>().WithMessage("*Jwt__SigningKey*");

    [Fact]
    public void SigningKey_UsesConfiguredValue_AndOnlyDevelopmentHasADefault()
    {
        var configured = new string('k', 40);
        JwtSigningKey.Resolve(Config("Jwt:SigningKey", configured), Env("Production")).KeySize.Should().Be(320);

        var first = JwtSigningKey.Resolve(Config("Jwt:SigningKey", ""), Env("Development"));
        var second = JwtSigningKey.Resolve(Config("Jwt:SigningKey", null), Env("Development"));
        first.Key.Should().Equal(second.Key, "services must accept each other's tokens locally");
    }

    [Theory]
    [InlineData("CF-Connecting-IP", "203.0.113.7", "203.0.113.7")]
    [InlineData("CF-Connecting-IP", "not-an-ip", "10.0.0.1")]
    [InlineData("CF-Connecting-IP", null, "10.0.0.1")]
    [InlineData("", "203.0.113.7", "10.0.0.1")]
    public void ClientIp_TrustsOnlyTheConfiguredHeader(string trustedHeader, string? sentValue, string expected)
    {
        var context = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection().AddSingleton(Config("ClientIp:TrustedHeader", trustedHeader)).BuildServiceProvider()
        };
        context.Connection.RemoteIpAddress = IPAddress.Parse("10.0.0.1");
        context.Request.Headers["X-Forwarded-For"] = "198.51.100.1";
        if (sentValue != null) context.Request.Headers["CF-Connecting-IP"] = sentValue;

        ClientIp.Get(context)!.ToString().Should().Be(expected);
    }
}
