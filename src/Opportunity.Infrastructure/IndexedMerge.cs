using Opportunity.Core;

namespace Opportunity.Infrastructure;

/// <summary>
/// Como um novo resultado indexado melhora um anúncio indexado já guardado, sem nunca piorá-lo:
/// leitura nova da página (com dados) substitui a anterior; resultado sem leitura da página nunca apaga dados já lidos
/// (só troca o formato antigo, que misturava trechos de busca).
/// Se a página nova NÃO trouxe um preço que já existia, a versão anterior é mantida INTEIRA: copiar o preço antigo para uma
/// versão nova a faria parecer lida agora (preço "atual" que a leitura atual não confirma) e misturaria dados de leituras diferentes.
/// </summary>
public static class IndexedMerge
{
    /// <summary>A leitura nova tem dados da página mas perdeu um preço que a versão guardada tinha: a versão guardada deve ser mantida.</summary>
    /// <remarks>Formato antigo (trecho de busca) não conta: o preço dele pode ser de outro anúncio e nunca é preservado.</remarks>
    public static bool KeepsPrevious(ListingInput incoming, decimal? oldPrice, string? oldDescription) =>
        IndexedListing.HasPageData(incoming.Description) && incoming.Price is null && oldPrice is not null
        && !IndexedListing.IsLegacy(oldDescription);

    public static ListingInput Merge(ListingInput incoming, string oldTitle, decimal? oldPrice, string? oldLocation, string? oldDescription)
    {
        var newHasPage = IndexedListing.HasPageData(incoming.Description);
        if (!newHasPage)
        {
            if (IndexedListing.IsLegacy(oldDescription)) return incoming;
            return incoming with { Title = oldTitle, Price = oldPrice, Location = oldLocation, Description = oldDescription };
        }
        // Mesmos campos da versão guardada => mesmo hash => nenhuma versão nova (a quem chama cabe não tratar como leitura atual).
        if (KeepsPrevious(incoming, oldPrice, oldDescription))
            return incoming with { Title = oldTitle, Price = oldPrice, Location = oldLocation, Description = oldDescription };
        // Local: leitura nova sem local não apaga o antigo (o preço, que alimenta o ranking, é tratado acima).
        return incoming with { Location = incoming.Location ?? (IndexedListing.IsLegacy(oldDescription) ? null : oldLocation) };
    }
}
