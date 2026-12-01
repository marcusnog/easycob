using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace EasyCob.IntegrationTests;

[Collection(ApiTestCollection.Name)]
public sealed class ProductsApiTests : IClassFixture<EasyCobApiFactory>
{
    private readonly EasyCobApiFactory factory;

    public ProductsApiTests(EasyCobApiFactory factory) => this.factory = factory;

    private HttpClient ClientFor(Guid tenant, string role)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Tenant-Id", tenant.ToString());
        client.DefaultRequestHeaders.Add("X-Role", role);
        return client;
    }

    private static async Task<JsonElement> ErrorsAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("errors").Clone();
    }

    private static async Task<Guid> CreateAsync(HttpClient client, string name)
    {
        var response = await client.PostAsJsonAsync("/products", new { name, unitPrice = 10m });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<IdResponse>())!.Id;
    }

    [Fact]
    public async Task CreateProduct_ValidRequest_Returns201()
    {
        var client = ClientFor(EasyCobApiFactory.FirstTenant, "Finance");
        var response = await client.PostAsJsonAsync("/products", new { name = "Plano Básico", description = "Mensal", unitPrice = 49.9m });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var id = (await response.Content.ReadFromJsonAsync<IdResponse>())!.Id;
        Assert.Equal($"/products/{id}", response.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task CreateProduct_ZeroPrice_ReturnsValidationProblemOnUnitPrice()
    {
        var client = ClientFor(EasyCobApiFactory.FirstTenant, "Finance");
        var errors = await ErrorsAsync(await client.PostAsJsonAsync("/products", new { name = "Grátis", unitPrice = 0m }));
        Assert.True(errors.TryGetProperty("unitPrice", out _));

        var rounded = await ErrorsAsync(await client.PostAsJsonAsync("/products", new { name = "Centavo", unitPrice = 0.004m }));
        Assert.True(rounded.TryGetProperty("unitPrice", out _));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task CreateProduct_EmptyName_ReturnsValidationProblemOnName(string name)
    {
        var client = ClientFor(EasyCobApiFactory.FirstTenant, "Finance");
        var errors = await ErrorsAsync(await client.PostAsJsonAsync("/products", new { name, unitPrice = 10m }));
        Assert.True(errors.TryGetProperty("name", out _));
    }

    [Fact]
    public async Task CreateProduct_NameWith121Chars_ReturnsValidationProblemOnName()
    {
        var client = ClientFor(EasyCobApiFactory.FirstTenant, "Finance");
        var errors = await ErrorsAsync(await client.PostAsJsonAsync("/products", new { name = new string('a', 121), unitPrice = 10m }));
        Assert.True(errors.TryGetProperty("name", out _));

        var ok = await client.PostAsJsonAsync("/products", new { name = new string('b', 120), unitPrice = 10m });
        Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
    }

    [Fact]
    public async Task CreateProduct_DescriptionWith501Chars_ReturnsValidationProblemOnDescription()
    {
        var client = ClientFor(EasyCobApiFactory.FirstTenant, "Finance");
        var errors = await ErrorsAsync(await client.PostAsJsonAsync("/products", new { name = "Longo", description = new string('d', 501), unitPrice = 10m }));
        Assert.True(errors.TryGetProperty("description", out _));

        var ok = await client.PostAsJsonAsync("/products", new { name = "Longo ok", description = new string('d', 500), unitPrice = 10m });
        Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
    }

    [Fact]
    public async Task CreateProduct_Viewer_IsForbidden()
    {
        var client = ClientFor(EasyCobApiFactory.FirstTenant, "Viewer");
        var response = await client.PostAsJsonAsync("/products", new { name = "Plano", unitPrice = 10m });
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task UpdateProduct_Valid_Returns204AndArchivedReturns404()
    {
        var finance = ClientFor(EasyCobApiFactory.FirstTenant, "Finance");
        var admin = ClientFor(EasyCobApiFactory.FirstTenant, "Admin");
        var id = await CreateAsync(finance, "Atualizável");

        var update = await finance.PutAsJsonAsync($"/products/{id}", new { name = "Atualizado", unitPrice = 20m });
        Assert.Equal(HttpStatusCode.NoContent, update.StatusCode);
        var invalid = await finance.PutAsJsonAsync($"/products/{id}", new { name = "", unitPrice = 20m });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/products/{id}")).StatusCode);
        var afterArchive = await finance.PutAsJsonAsync($"/products/{id}", new { name = "Atualizado", unitPrice = 20m });
        Assert.Equal(HttpStatusCode.NotFound, afterArchive.StatusCode);
    }

    [Fact]
    public async Task ArchiveProduct_Finance_IsForbiddenAndAdmin_Returns204AndHidesFromList()
    {
        var finance = ClientFor(EasyCobApiFactory.FirstTenant, "Finance");
        var admin = ClientFor(EasyCobApiFactory.FirstTenant, "Admin");
        var id = await CreateAsync(finance, "Arquivável Zeta");

        Assert.Equal(HttpStatusCode.Forbidden, (await finance.DeleteAsync($"/products/{id}")).StatusCode);
        Assert.Contains(id.ToString(), await admin.GetStringAsync("/products"));
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/products/{id}")).StatusCode);

        Assert.DoesNotContain(id.ToString(), await admin.GetStringAsync("/products"));
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync($"/products/{id}")).StatusCode);
    }

    [Fact]
    public async Task ListProducts_Viewer_CanRead()
    {
        // A busca usa EF.Functions.ILike (Npgsql), que o provedor InMemory não executa; não é coberta aqui.
        var finance = ClientFor(EasyCobApiFactory.FirstTenant, "Finance");
        var viewer = ClientFor(EasyCobApiFactory.FirstTenant, "Viewer");
        var id = await CreateAsync(finance, "Consultoria Listada");

        var response = await viewer.GetAsync("/products");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(id.ToString(), await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task GetProduct_OtherTenant_ReturnsNotFound()
    {
        var owner = ClientFor(EasyCobApiFactory.FirstTenant, "Finance");
        var other = ClientFor(EasyCobApiFactory.SecondTenant, "Owner");
        var id = await CreateAsync(owner, "Privado");

        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync($"/products/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/products/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PutAsJsonAsync($"/products/{id}", new { name = "X", unitPrice = 1m })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync($"/products/{id}")).StatusCode);
        Assert.DoesNotContain(id.ToString(), await other.GetStringAsync("/products"));
    }

    private sealed record IdResponse(Guid Id);
}

/// <summary>
/// Serializa as classes que compartilham o banco InMemory "api-tests" via EasyCobApiFactory;
/// em paralelo, a semeadura dos tenants e as escritas concorrentes geram falhas intermitentes.
/// </summary>
[CollectionDefinition(Name)]
public sealed class ApiTestCollection
{
    public const string Name = "api-tests";
}
