using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Portal.Services;

namespace Portal.Tests;

/// <summary>
/// Обзорная страница <c>/</c> после настоящего OIDC-входа (<see cref="FormSession"/>): блок «Роли и сервисы» —
/// роли по-прежнему константы портала, сервисы только из Keycloak (локального списка в портале нет):
/// availableServices своей организации, у суперадмина — реестр всех известных Keycloak имён.
/// </summary>
public sealed class PortalIndexPageTests : IClassFixture<PortalFactory>
{
    private const string Root = "root@rulink.example";                 // суперадмин
    private const string Alice = "alice@orga.example.com";             // админ организации orga

    private readonly PortalFactory _factory;

    public PortalIndexPageTests(PortalFactory factory) => _factory = factory;

    private ServiceDirectory Directory => _factory.Services.GetRequiredService<ServiceDirectory>();

    [Fact]
    public async Task Org_Admin_Sees_Own_Available_Services_From_Keycloak()
    {
        // набор orga в Keycloak: cryptoservice + someservice (cadastralanalyticservice убран) — страница показывает ровно его
        var orga = _factory.FakeAdmin.Orgs["org-orga-id"];
        _factory.FakeAdmin.Orgs["org-orga-id"] = orga with { Services = ["cryptoservice", "someservice"] };
        try
        {
            var browser = await FormSession.SignInAsync(_factory, Alice, "orga", ["user", "admin"], ["orga-managers"],
                sub: _factory.FakeAdmin.User(Alice).Id); // sub = id в фейке: сессия сверяется с Keycloak (аудит M4)
            var html = await browser.GetAsync("/");

            Assert.Equal(HttpStatusCode.OK, browser.Status);
            Assert.Contains("Организация:</b> orga", html);
            Assert.Contains("Роли (фиксированные, создавать нельзя):", html);
            Assert.Contains("<code>user</code>, <code>admin</code>, <code>auditor</code>", html);
            Assert.Contains("Сервисы организации (availableServices из Keycloak):", html);
            var cryptoservice = Directory.DisplayNameOf("cryptoservice");
            Assert.Contains(cryptoservice == "cryptoservice" ? "cryptoservice" : $"{cryptoservice} (cryptoservice)", html);
            Assert.Contains("someservice", html);
            Assert.DoesNotContain("cadastralanalyticservice", html);
        }
        finally
        {
            _factory.FakeAdmin.Orgs["org-orga-id"] = orga;
        }
    }

    [Fact]
    public async Task Super_Admin_Sees_All_Services_Known_To_Keycloak()
    {
        // у суперадмина нет организации — реестр: объединение availableServices всех организаций
        var orgb = _factory.FakeAdmin.Orgs["org-orgb-id"];
        _factory.FakeAdmin.Orgs["org-orgb-id"] = orgb with { Services = [.. orgb.Services, "partnerservice"] };
        try
        {
            // суперадмин — роль superadmin (аудит 01.12.2026 H2), sub = id root в фейке
            var browser = await FormSession.SignInAsync(_factory, Root, null, ["user", "superadmin"], [], sub: FakeKeycloakAdmin.RootId);
            var html = await browser.GetAsync("/");

            Assert.Equal(HttpStatusCode.OK, browser.Status);
            Assert.Contains("Сервисы (реестр Keycloak — availableServices всех организаций):", html);
            foreach (var s in new[] { "cryptoservice", "cadastralservice", "cadastralanalyticservice", "partnerservice" })
                Assert.Contains(s, html);
        }
        finally
        {
            _factory.FakeAdmin.Orgs["org-orgb-id"] = orgb;
        }
    }
}
