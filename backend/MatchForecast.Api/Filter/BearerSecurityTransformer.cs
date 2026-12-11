using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace MatchForecast.Api.Filter;

/// <summary>
/// Yerleşik OpenAPI dokümanına başlık, açıklama ve Bearer şemasını ekler; [AllowAnonymous] olmayan her operasyonu bu şemayla işaretler.
/// </summary>
/// <remarks>
/// Swashbuckle'daki BearerSecurityOperationFilter'ın yerini alır.
/// Scalar'da kilit ikonu yalnızca korunan uçlarda görünür; "Authentication" alanına girilen token bu isteklere otomatik eklenir.
/// Şema HTTP bearer türündedir, token başına "Bearer " yazmadan girilir.
/// </remarks>
public sealed class BearerSecurityTransformer : IOpenApiDocumentTransformer, IOpenApiOperationTransformer
{
    public const string SchemeName = "Bearer";

    public Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
    {
        document.Info = new OpenApiInfo
        {
            Title = "MatchForecast API",
            Version = "v1",
            Description = "Futbol maçları ve LLM (Gemini / Claude / Groq / Ollama) destekli tahmin analizi API'si. Accept-Language: tr | en"
        };

        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        document.Components.SecuritySchemes[SchemeName] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT",
            Description = "GET /api/auth/token ile aldığınız accessToken değeri."
        };

        return Task.CompletedTask;
    }

    public Task TransformAsync(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        // EndpointMetadata hem controller hem action seviyesindeki attribute'ları içerir.
        if (context.Description.ActionDescriptor.EndpointMetadata.OfType<IAllowAnonymous>().Any())
            return Task.CompletedTask;

        operation.Security =
        [
            new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference(SchemeName, context.Document)] = []
            }
        ];

        operation.Responses ??= new OpenApiResponses();
        operation.Responses.TryAdd("401", new OpenApiResponse { Description = "Unauthorized — geçerli Bearer token gerekli." });

        return Task.CompletedTask;
    }
}