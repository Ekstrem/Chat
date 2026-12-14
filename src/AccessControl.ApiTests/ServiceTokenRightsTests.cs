using System.Security.Claims;
using AccessControl.Api.Controllers;
using AccessControl.Api.Security;
using AccessControl.Application;
using AccessControl.InternalContracts;
using Chat.Shared.Security;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace AccessControl.ApiTests;

public sealed class ServiceTokenRightsTests
{
    [Fact]
    public async Task ServiceToken_CanReadRights_ViaHttpContract()
    {
        var mediator = new Mock<IMediator>();
        mediator
            .Setup(instance => instance.Send(It.IsAny<MyRightsQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new RightsView { Product = "Chat", Role = "@BE" });

        var controller = new AccessController(mediator.Object);
        var services = new ServiceCollection();
        services.AddSingleton(new ChatAuthenticationState(false, false));
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                RequestServices = services.BuildServiceProvider(),
                User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                {
                    new Claim("product", "Chat"),
                    new Claim("role", "@BE"),
                    new Claim("kind", "service")
                }, "test"))
            }
        };

        var result = await controller.Rights("Chat", "@BE", CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        Assert.Equal("Chat", Assert.IsType<RightsView>(ok.Value).Product);
    }

    [Fact]
    public async Task CanWrite_UsesOnlyTrustedMiddlewareMarkerForExactDevGrant()
    {
        var mediator = new Mock<IMediator>();
        mediator.Setup(instance => instance.Send(It.IsAny<CanWriteQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VerdictView { Allowed = false });
        var controller = new AccessController(mediator.Object);
        var services = new ServiceCollection();
        services.AddSingleton(new ChatAuthenticationState(false, false));
        var context = new DefaultHttpContext
        {
            RequestServices = services.BuildServiceProvider(),
            User = new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim("product", "Chat"), new Claim("role", "@service"), new Claim("kind", "service")
            }, "test"))
        };
        controller.ControllerContext = new ControllerContext { HttpContext = context };
        var request = new VerdictRequest { Product = "Chat", Role = "@AR", Target = "@DO@Chat", Now = 1 };
        await controller.CanWrite(request, CancellationToken.None);
        mediator.Verify(instance => instance.Send(It.Is<CanWriteQuery>(query =>
            !query.RequireExactDevGrant), It.IsAny<CancellationToken>()), Times.Once);
        context.Items[BoardDevServiceScopeMiddleware.ExactGrantRequiredItem] = true;
        await controller.CanWrite(request, CancellationToken.None);
        mediator.Verify(instance => instance.Send(It.Is<CanWriteQuery>(query =>
            query.RequireExactDevGrant), It.IsAny<CancellationToken>()), Times.Once);
    }
}
