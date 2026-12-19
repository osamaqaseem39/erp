using ERP.Api.OpenApi;
using ERP.Api.Security;
using ERP.Application.Manufacturing;
using ERP.Shared.DTOs.Manufacturing;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers.Manufacturing;

/// <summary>
/// Planning (client forms 1-3): sales forecasts, demand forecasts and 3-month production plans, with the
/// plan's material requirement and a draft purchase requisition. Permissions follow the route:
/// manufacturing.salesForecasts.*, manufacturing.demandForecasts.*, manufacturing.productionPlans.*.
/// </summary>
[Authorize]
[ApiController]
[Route("api/manufacturing")]
[ProducesBadRequest]
[ProducesUnauthorized]
[ProducesForbidden]
public class PlanningController : ERP.Api.Abstractions.ControllerBase
{
    private readonly IPlanningService _service;

    public PlanningController(IPlanningService service, ILogger<PlanningController> logger) : base(logger)
    {
        _service = service;
    }

    private Guid Tenant => HttpContext.RequireTenantId();
    private Guid UserId => User.RequireUserId();

    // ---------- sales forecasts ----------

    [HttpGet("sales-forecasts")]
    public async Task<ActionResult<IReadOnlyList<SalesForecastDto>>> GetSales() => Ok(await _service.GetSalesForecastsAsync(Tenant));

    [HttpGet("sales-forecasts/{id:guid}")]
    public async Task<ActionResult<SalesForecastDto>> GetSale(Guid id) => Ok(await _service.GetSalesForecastAsync(id, Tenant));

    [HttpPost("sales-forecasts")]
    public async Task<ActionResult<SalesForecastDto>> CreateSale([FromBody] SaveSalesForecastDto dto)
    {
        var created = await _service.CreateSalesForecastAsync(dto, Tenant, UserId);
        return CreatedAtAction(nameof(GetSale), new { id = created.Id }, created);
    }

    [HttpPut("sales-forecasts/{id:guid}")]
    public async Task<ActionResult<SalesForecastDto>> UpdateSale(Guid id, [FromBody] SaveSalesForecastDto dto) =>
        Ok(await _service.UpdateSalesForecastAsync(id, dto, Tenant, UserId));

    [HttpDelete("sales-forecasts/{id:guid}")]
    public async Task<IActionResult> DeleteSale(Guid id)
    {
        await _service.DeleteSalesForecastAsync(id, Tenant);
        return NoContent();
    }

    [HttpPost("sales-forecasts/{id:guid}/submit")]
    public async Task<ActionResult<SalesForecastDto>> SubmitSale(Guid id) => Ok(await _service.SubmitSalesForecastAsync(id, Tenant, UserId));

    [HttpPost("sales-forecasts/{id:guid}/decide")]
    public async Task<ActionResult<SalesForecastDto>> DecideSale(Guid id, [FromBody] PlanDecisionDto dto) =>
        Ok(await _service.DecideSalesForecastAsync(id, dto, Tenant, UserId));

    // ---------- demand forecasts ----------

    [HttpGet("demand-forecasts")]
    public async Task<ActionResult<IReadOnlyList<DemandForecastDto>>> GetDemands() => Ok(await _service.GetDemandForecastsAsync(Tenant));

    [HttpGet("demand-forecasts/{id:guid}")]
    public async Task<ActionResult<DemandForecastDto>> GetDemand(Guid id) => Ok(await _service.GetDemandForecastAsync(id, Tenant));

    [HttpPost("demand-forecasts")]
    public async Task<ActionResult<DemandForecastDto>> CreateDemand([FromBody] SaveDemandForecastDto dto)
    {
        var created = await _service.CreateDemandForecastAsync(dto, Tenant, UserId);
        return CreatedAtAction(nameof(GetDemand), new { id = created.Id }, created);
    }

    /// <summary>Build a demand forecast from an approved sales forecast or from posted sales history.</summary>
    [HttpPost("demand-forecasts/generate")]
    public async Task<ActionResult<DemandForecastDto>> GenerateDemand([FromBody] GenerateDemandForecastDto dto)
    {
        var created = await _service.GenerateDemandForecastAsync(dto, Tenant, UserId);
        return CreatedAtAction(nameof(GetDemand), new { id = created.Id }, created);
    }

    [HttpPut("demand-forecasts/{id:guid}")]
    public async Task<ActionResult<DemandForecastDto>> UpdateDemand(Guid id, [FromBody] SaveDemandForecastDto dto) =>
        Ok(await _service.UpdateDemandForecastAsync(id, dto, Tenant, UserId));

    [HttpDelete("demand-forecasts/{id:guid}")]
    public async Task<IActionResult> DeleteDemand(Guid id)
    {
        await _service.DeleteDemandForecastAsync(id, Tenant);
        return NoContent();
    }

    [HttpPost("demand-forecasts/{id:guid}/submit")]
    public async Task<ActionResult<DemandForecastDto>> SubmitDemand(Guid id) => Ok(await _service.SubmitDemandForecastAsync(id, Tenant, UserId));

    [HttpPost("demand-forecasts/{id:guid}/decide")]
    public async Task<ActionResult<DemandForecastDto>> DecideDemand(Guid id, [FromBody] PlanDecisionDto dto) =>
        Ok(await _service.DecideDemandForecastAsync(id, dto, Tenant, UserId));

    // ---------- production plans ----------

    [HttpGet("production-plans")]
    public async Task<ActionResult<IReadOnlyList<ProductionPlanDto>>> GetPlans() => Ok(await _service.GetProductionPlansAsync(Tenant));

    [HttpGet("production-plans/{id:guid}")]
    public async Task<ActionResult<ProductionPlanDto>> GetPlan(Guid id) => Ok(await _service.GetProductionPlanAsync(id, Tenant));

    [HttpPost("production-plans")]
    public async Task<ActionResult<ProductionPlanDto>> CreatePlan([FromBody] SaveProductionPlanDto dto)
    {
        var created = await _service.CreateProductionPlanAsync(dto, Tenant, UserId);
        return CreatedAtAction(nameof(GetPlan), new { id = created.Id }, created);
    }

    /// <summary>Build a production plan from an approved demand forecast (opening stock from inventory).</summary>
    [HttpPost("production-plans/generate")]
    public async Task<ActionResult<ProductionPlanDto>> GeneratePlan([FromBody] GenerateProductionPlanDto dto)
    {
        var created = await _service.GenerateProductionPlanAsync(dto, Tenant, UserId);
        return CreatedAtAction(nameof(GetPlan), new { id = created.Id }, created);
    }

    [HttpPut("production-plans/{id:guid}")]
    public async Task<ActionResult<ProductionPlanDto>> UpdatePlan(Guid id, [FromBody] SaveProductionPlanDto dto) =>
        Ok(await _service.UpdateProductionPlanAsync(id, dto, Tenant, UserId));

    [HttpDelete("production-plans/{id:guid}")]
    public async Task<IActionResult> DeletePlan(Guid id)
    {
        await _service.DeleteProductionPlanAsync(id, Tenant);
        return NoContent();
    }

    [HttpPost("production-plans/{id:guid}/submit")]
    public async Task<ActionResult<ProductionPlanDto>> SubmitPlan(Guid id) => Ok(await _service.SubmitProductionPlanAsync(id, Tenant, UserId));

    [HttpPost("production-plans/{id:guid}/decide")]
    public async Task<ActionResult<ProductionPlanDto>> DecidePlan(Guid id, [FromBody] PlanDecisionDto dto) =>
        Ok(await _service.DecideProductionPlanAsync(id, dto, Tenant, UserId));

    /// <summary>BOM explosion of the plan's net production, less stock on hand and open PO quantity.</summary>
    [HttpGet("production-plans/{id:guid}/materials")]
    public async Task<ActionResult<MaterialRequirementResultDto>> Materials(Guid id) => Ok(await _service.GetMaterialRequirementAsync(id, Tenant));

    /// <summary>Report form of the material requirement (portal report screen with a plan picker).</summary>
    [HttpGet("material-requirements")]
    public async Task<ActionResult<MaterialRequirementResultDto>> MaterialReport([FromQuery] Guid productionPlanId) =>
        productionPlanId == Guid.Empty
            ? Ok(new MaterialRequirementResultDto())
            : Ok(await _service.GetMaterialRequirementAsync(productionPlanId, Tenant));

    /// <summary>Raise a draft purchase requisition for the materials still to buy.</summary>
    [HttpPost("production-plans/{id:guid}/requisition")]
    public async Task<ActionResult<ProductionPlanDto>> Requisition(Guid id) => Ok(await _service.CreateRequisitionAsync(id, Tenant, UserId));
}
