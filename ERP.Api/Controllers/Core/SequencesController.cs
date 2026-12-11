using ERP.Api.OpenApi;
using ERP.Infrastructure.Numbering;
using ERP.Shared.DTOs.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers.Core;

/// <summary>Document numbering (prefix, digits, yearly reset, next number) for the current tenant.</summary>
[ApiController]
[Route("api/core/sequences")]
[Authorize]
[ProducesBadRequest]
[ProducesUnauthorized]
[ProducesForbidden]
[ProducesNotFound]
public class SequencesController : ControllerBase
{
    private readonly IDocumentNumberService _numbers;

    public SequencesController(IDocumentNumberService numbers)
    {
        _numbers = numbers;
    }

    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<DocumentSequenceDto>), OpenApiResponseTypes.Ok)]
    public async Task<ActionResult<IReadOnlyList<DocumentSequenceDto>>> List(CancellationToken cancellationToken) =>
        Ok(await _numbers.ListAsync(cancellationToken));

    /// <summary>One numbering series, so the page can open it (QA ORG-006).</summary>
    [HttpGet("{key}")]
    [ProducesResponseType(typeof(DocumentSequenceDto), OpenApiResponseTypes.Ok)]
    public async Task<ActionResult<DocumentSequenceDto>> Get(string key, CancellationToken cancellationToken)
    {
        var match = (await _numbers.ListAsync(cancellationToken))
            .FirstOrDefault(s => string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase));
        return match is null ? NotFound() : Ok(match);
    }

    [HttpPut("{key}")]
    [ProducesResponseType(typeof(DocumentSequenceDto), OpenApiResponseTypes.Ok)]
    public async Task<ActionResult<DocumentSequenceDto>> Update(string key, [FromBody] UpdateDocumentSequenceDto dto, CancellationToken cancellationToken) =>
        Ok(await _numbers.UpdateAsync(key, dto, cancellationToken));
}
