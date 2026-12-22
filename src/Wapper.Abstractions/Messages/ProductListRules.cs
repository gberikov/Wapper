using Wapper.Templates;

namespace Wapper.Messages;

/// <summary>
/// What Meta accepts as a list of products, in one place for the send that refuses a bad one and
/// for <see cref="TemplateValidation"/>, which reports it beforehand.
/// </summary>
internal static class ProductListRules
{
    private const int MaxProducts = 30;
    private const int MaxTemplateSections = 10;
    private const int MaxTitleLength = 24;

    /// <summary>The first thing wrong with the sections, or null when nothing is.</summary>
    /// <param name="sections">The sections of the list.</param>
    /// <param name="template">
    /// Whether a template carries them. Meta documents the number of sections for it only.
    /// </param>
    public static (TemplateProblem Problem, string Description)? Check(
        IReadOnlyList<ProductSection> sections,
        bool template)
    {
        if (template && sections.Count > MaxTemplateSections)
        {
            return (
                TemplateProblem.Unexpected,
                $"A product list template carries at most {MaxTemplateSections} sections, and this " +
                $"one has {sections.Count}.");
        }

        var products = sections.Sum(section => section.ProductIds.Count);

        if (products is 0 or > MaxProducts)
        {
            return (
                products == 0 ? TemplateProblem.Missing : TemplateProblem.Unexpected,
                $"A product list carries one to {MaxProducts} products across all its sections, " +
                $"and this one has {products}.");
        }

        for (var s = 0; s < sections.Count; s++)
        {
            var section = sections[s];

            if (section.ProductIds.Count == 0)
            {
                return (TemplateProblem.Missing, $"Section {s + 1} has no products.");
            }

            if (sections.Count > 1 && string.IsNullOrWhiteSpace(section.Title))
            {
                return (
                    TemplateProblem.Missing,
                    $"With more than one section, the title of section {s + 1} is required, and " +
                    "this one is empty.");
            }

            if (section.Title?.Length > MaxTitleLength)
            {
                return (
                    TemplateProblem.Unexpected,
                    $"The title of section {s + 1} is at most {MaxTitleLength} characters, and " +
                    $"this one is {section.Title.Length}.");
            }

            for (var p = 0; p < section.ProductIds.Count; p++)
            {
                if (string.IsNullOrWhiteSpace(section.ProductIds[p]))
                {
                    return (
                        TemplateProblem.Missing,
                        $"The id of product {p + 1} of section {s + 1} is required, and this one is empty.");
                }
            }
        }

        return null;
    }
}
