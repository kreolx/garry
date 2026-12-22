using Hogsmeade.Contracts.Protocol;

namespace Hogsmeade.Server.Modules.Progression;

public sealed class ProgressionService(IProgressionStore store) : IProgressionService
{
    public Task<ProgressionSnapshot> GetOrCreateAsync(Guid playerId, CancellationToken cancellationToken = default) =>
        store.GetOrCreateAsync(playerId, cancellationToken);

    public async Task<ProgressionAwardResult> AwardExperienceAsync(
        Guid playerId,
        long amount,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        if (amount <= 0 || !ProgressionValidation.IsValidIdempotencyKey(idempotencyKey))
        {
            var state = await store.GetOrCreateAsync(playerId, cancellationToken).ConfigureAwait(false);
            var message = amount <= 0
                ? "Experience amount must be positive."
                : "Idempotency key must be a non-empty printable string of at most 128 characters.";
            return new ProgressionAwardResult(false, false, ErrorCode.InvalidPayload, message, state, state.Level);
        }

        return await store.AwardExperienceAsync(playerId, amount, idempotencyKey, cancellationToken).ConfigureAwait(false);
    }

    public async Task<ProgressionSelectionResult> SelectSpellAsync(
        Guid playerId,
        string offerId,
        string spellId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(offerId) || string.IsNullOrWhiteSpace(spellId))
        {
            var state = await store.GetOrCreateAsync(playerId, cancellationToken).ConfigureAwait(false);
            return new ProgressionSelectionResult(
                false,
                false,
                ErrorCode.InvalidPayload,
                "Offer id and spell id are required.",
                state);
        }

        return await store.SelectSpellAsync(playerId, offerId, spellId, cancellationToken).ConfigureAwait(false);
    }
}
