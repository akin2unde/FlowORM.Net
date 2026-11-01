using FlowORM.Net.ReferenceValidation;
using FlowORM.Net.Services;

namespace FlowORM.Net.Sample.Api;

/// <summary>Shows explicit reference validation before saving an invoice.</summary>
public sealed class ReferenceValidationExamples(IDataRepository repository)
{
    /// <summary>Validates the referenced customer and then saves the invoice.</summary>
    public async Task SaveValidatedInvoice(Invoice invoice,
        CancellationToken cancellationToken = default)
    {
        await ReferenceValidator.ValidateReference(
            invoice, repository, cancellationToken);
        await repository.Save(invoice, cancellationToken: cancellationToken);
    }

    /// <summary>Shows how to bypass optional reference validation intentionally.</summary>
    public Task SaveWithoutReferenceValidation(Invoice invoice,
        CancellationToken cancellationToken = default) =>
        repository.Save(invoice, cancellationToken: cancellationToken);
}
