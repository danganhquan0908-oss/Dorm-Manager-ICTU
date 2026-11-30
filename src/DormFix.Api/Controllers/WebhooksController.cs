using DormFix.Application.DTOs.Billing;
using DormFix.Application.DTOs.Common;
using DormFix.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DormFix.Api.Controllers;

/// <summary>
/// Receives authenticated bank transfer webhooks from SePay for KTX utility bills and MPS parking contracts.
/// </summary>
[ApiController]
[Route("api/webhooks")]
[AllowAnonymous]
public sealed class WebhooksController(SePayWebhookService sePayWebhookService) : ControllerBase
{
    private readonly SePayWebhookService _sePayWebhookService = sePayWebhookService;

    [HttpPost("sepay")]
    [ProducesResponseType(typeof(SePayWebhookResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> ReceiveSePayWebhook([FromBody] SePayWebhookPayload? payload, CancellationToken cancellationToken)
    {
        if (payload is null)
            return BadRequest(ApiResponse.Fail("Payload webhook không hợp lệ."));

        try
        {
            var authorizationHeader = Request.Headers.Authorization.ToString();
            var result = await _sePayWebhookService.ProcessWebhookAsync(authorizationHeader, payload, cancellationToken);
            return Ok(result);
        }
        catch (UnauthorizedAccessException ex)
        {
            return Unauthorized(ApiResponse.Fail(ex.Message));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ApiResponse.Fail(ex.Message));
        }
    }
}
