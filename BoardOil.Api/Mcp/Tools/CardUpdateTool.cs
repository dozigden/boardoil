using BoardOil.Abstractions.Card;
using BoardOil.Contracts.Auth;
using BoardOil.Contracts.Card;
using BoardOil.Contracts.Common;
using BoardOil.Mcp.Contracts;
using BoardOil.Mcp.Contracts.Schemas;

namespace BoardOil.Api.Mcp;

public sealed class CardUpdateTool(
    ICardService cardService,
    IMcpAuthorisationService authorisationService) : McpToolBase<CardUpdateInput, CardMutationOutput>(authorisationService)
{
    private readonly ICardService _cardService = cardService;

    public override McpToolDefinition Definition { get; } =
        new(ToolNames.CardUpdate, "Update one or more fields on a live card. Omitted fields keep their current values. Description and tagNames replace the whole field. Use card_get when adding to the current description or tag list, and card_options_get to resolve valid IDs and existing tag or slick names. To add a BoardOil-hosted image, use card_attachment_upload and insert its markdownSnippet into the description after the HTTP PUT succeeds.", ToolSchemas.CardUpdateInput, ToolSchemas.CardUpdateOutput, MachinePatScopes.McpWrite, ToolDiscoveryOrder.CardUpdate, McpToolBehaviours.IdempotentDestructive);

    protected override async Task<McpToolResult<CardMutationOutput>> ExecuteCoreAsync(
        McpInvocationContext context,
        CardUpdateInput input,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var changes = input.Changes with { BoardColumnId = input.ColumnId };
        IReadOnlyList<ValidationError> validationErrors =
        [
            ..McpToolCallHelpers.ValidateRequiredIdentifier(input.BoardId, "boardId"),
            ..McpToolCallHelpers.ValidateRequiredIdentifier(input.Id, "id"),
            ..McpToolCallHelpers.ValidateOptionalIdentifier(input.ColumnId, "columnId"),
            ..McpToolCallHelpers.ValidateOptionalIdentifier(input.AssignedUserId, "assignedUserId")
        ];
        if (changes.CardTypeId.IsSpecified)
        {
            validationErrors = [..validationErrors, ..McpToolCallHelpers.ValidateRequiredIdentifier(input.CardTypeId, "cardTypeId")];
        }
        if (validationErrors.Count > 0)
        {
            return Failure(validationErrors);
        }
        if (!changes.HasEdits)
        {
            return Failure(new McpToolError("validation_failed", "Provide at least one card field to update.", 400));
        }

        var boardId = input.BoardId!.Value;
        var cardId = input.Id!.Value;

        var accessError = AuthorisationService.EnsureToolAccess(context.AccessContext, Definition.RequiredScope, boardId);
        if (accessError is not null)
        {
            return Failure(accessError);
        }

        var result = await _cardService.ApplyCardChangesAsync(boardId, cardId, changes, context.ActorUserId);
        if (!result.Success || result.Data is null)
        {
            return Failure(result.ToMcpError());
        }

        return Success(new CardMutationOutput(result.Data.Id, "updated"));
    }
}
