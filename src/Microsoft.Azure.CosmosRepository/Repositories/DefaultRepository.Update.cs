// Copyright (c) David Pine. All rights reserved.
// Licensed under the MIT License.

// ReSharper disable once CheckNamespace
namespace Microsoft.Azure.CosmosRepository;

internal sealed partial class DefaultRepository<TItem>
{
    /// <inheritdoc/>
    public async ValueTask<TItem> UpdateAsync(
        TItem value,
        bool ignoreEtag = false,
        CancellationToken cancellationToken = default)
    {
        (var optimizeBandwidth, ItemRequestOptions options) = RequestOptions;
        Container container =
            await containerProvider.GetContainerAsync()
                .ConfigureAwait(false);

        if (value is IItemWithEtag valueWithEtag && !ignoreEtag)
        {
            options.IfMatchEtag = string.IsNullOrWhiteSpace(valueWithEtag.Etag)
                ? default
                : valueWithEtag.Etag;
        }

        ItemResponse<TItem> response =
            await container.UpsertItemAsync(value, new PartitionKey(value.PartitionKey), options,
                    cancellationToken)
                .ConfigureAwait(false);

        TryLogDebugDetails(logger, () => $"Updated: {JsonConvert.SerializeObject(value)}");

        return optimizeBandwidth ? value : response.Resource;
    }

    /// <inheritdoc/>
    public async ValueTask<IEnumerable<TItem>> UpdateAsync(
        IEnumerable<TItem> values,
        bool ignoreEtag = false,
        CancellationToken cancellationToken = default)
    {
        IEnumerable<Task<TItem>> updateTasks =
            values.Select(value => UpdateAsync(value, ignoreEtag, cancellationToken).AsTask())
                .ToList();

        await Task.WhenAll(updateTasks).ConfigureAwait(false);

        return updateTasks.Select(x => x.Result);
    }

    public async ValueTask UpdateAsync(string id,
        Action<IPatchOperationBuilder<TItem>> builder,
        string? partitionKeyValue = null,
        string? etag = default,
        CancellationToken cancellationToken = default)
    {
        CosmosPropertyNamingPolicy? propertyNamingPolicy =
            optionsMonitor.CurrentValue.SerializationOptions?.PropertyNamingPolicy;
        IPatchOperationBuilder<TItem> patchOperationBuilder = new PatchOperationBuilder<TItem>(propertyNamingPolicy);

        builder(patchOperationBuilder);

        IReadOnlyList<PatchOperation> patchOperations = patchOperationBuilder.PatchOperations;
        PatchOperationLimits.ThrowIfExceeded(patchOperations.Count, nameof(builder));

        Container container = await containerProvider.GetContainerAsync();

        partitionKeyValue ??= id;
        var ifMatchEtag = string.IsNullOrWhiteSpace(etag) ? null : etag;

        if (patchOperations.Count <= PatchOperationLimits.MaxOperationsPerPatch)
        {
            PatchItemRequestOptions patchItemRequestOptions = new() { IfMatchEtag = ifMatchEtag };

            await container.PatchItemAsync<TItem>(id, new PartitionKey(partitionKeyValue),
                patchOperations, patchItemRequestOptions, cancellationToken);

            return;
        }

        await PatchInBatchAsync(container, id, partitionKeyValue, patchOperations, ifMatchEtag, cancellationToken)
            .ConfigureAwait(false);
    }

    // Cosmos DB caps a single patch at 10 operations, so larger patches are applied atomically
    // as multiple PatchItem operations on the same item within one transactional batch.
    private static async Task PatchInBatchAsync(
        Container container,
        string id,
        string partitionKeyValue,
        IReadOnlyList<PatchOperation> patchOperations,
        string? ifMatchEtag,
        CancellationToken cancellationToken)
    {
        TransactionalBatch batch = container.CreateTransactionalBatch(new PartitionKey(partitionKeyValue));

        for (var i = 0; i < patchOperations.Count; i += PatchOperationLimits.MaxOperationsPerPatch)
        {
            List<PatchOperation> chunk = patchOperations
                .Skip(i)
                .Take(PatchOperationLimits.MaxOperationsPerPatch)
                .ToList();

            // The batch is evaluated against a single snapshot, so only the first operation carries the etag.
            TransactionalBatchPatchItemRequestOptions? options = i is 0 && ifMatchEtag is not null
                ? new TransactionalBatchPatchItemRequestOptions { IfMatchEtag = ifMatchEtag }
                : null;

            batch.PatchItem(id, chunk, options);
        }

        using TransactionalBatchResponse response = await batch.ExecuteAsync(cancellationToken)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            throw new CosmosException(
                response.ErrorMessage ?? $"Failed to patch item '{id}'.",
                response.StatusCode,
                0,
                response.ActivityId,
                response.RequestCharge);
        }
    }
}