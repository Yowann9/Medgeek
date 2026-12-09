using Medgeek.Core;
using Medgeek.Core.Diagnostics;
using Medgeek.Core.Formatting;
using Medgeek.Core.Intervention;
using Medgeek.Core.Settings;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Medgeek.Reporting;

/// <summary>
/// Rapport d'intervention remis au client : état avant / après, ce qui a été fait,
/// tests de fiabilité et recommandations. En mode « analyse seule », c'est un bilan avec propositions.
/// </summary>
public static class InterventionPdf
{
    static InterventionPdf() => QuestPDF.Settings.License = LicenseType.Community;

    private const string Ink = "#1F2328";
    private const string Muted = "#6B7280";
    private const string Line = "#E5E7EB";
    private const string Accent = "#159A8C";
    private const string Soft = "#F6F8FA";

    public static void Generate(InterventionRecord r, CompanyInfo company, string? logoPath, string outputPath)
    {
        byte[]? logo = null;
        if (!string.IsNullOrWhiteSpace(logoPath) && File.Exists(logoPath))
        {
            try { logo = File.ReadAllBytes(logoPath); } catch { logo = null; }
        }
        var analysis = r.Mode == InterventionMode.AnalyseSeule;

        Document.Create(doc =>
        {
            doc.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(36);
                page.DefaultTextStyle(t => t.FontSize(10).FontColor(Ink));
                page.Header().Element(c => Header(c, r, company, logo, analysis));
                page.Content().PaddingVertical(14).Element(c => Body(c, r, analysis));
                page.Footer().AlignCenter().Text(t =>
                {
                    t.DefaultTextStyle(s => s.FontSize(8).FontColor(Muted));
                    t.Span($"{company.Name} — rapport établi avec Medgeek — page ");
                    t.CurrentPageNumber();
                    t.Span(" / ");
                    t.TotalPages();
                });
            });
        }).GeneratePdf(outputPath);
    }

    private static void Header(IContainer c, InterventionRecord r, CompanyInfo company, byte[]? logo, bool analysis)
    {
        c.BorderBottom(2).BorderColor(Accent).PaddingBottom(10).Row(row =>
        {
            row.RelativeItem().Row(left =>
            {
                if (logo is not null) left.ConstantItem(60).Height(50).Image(logo).FitArea();
                left.RelativeItem().PaddingLeft(logo is null ? 0 : 10).Column(col =>
                {
                    col.Item().Text(company.Name).FontSize(16).Bold().FontColor(Accent);
                    foreach (var line in new[] { company.Address, company.Phone, company.Email, company.Website })
                        if (!string.IsNullOrWhiteSpace(line)) col.Item().Text(line).FontSize(8).FontColor(Muted);
                    if (!string.IsNullOrWhiteSpace(company.Siret)) col.Item().Text($"SIRET {company.Siret}").FontSize(8).FontColor(Muted);
                });
            });
            row.ConstantItem(220).AlignRight().Column(col =>
            {
                col.Item().AlignRight().Text(analysis ? "Bilan de l'ordinateur" : "Rapport d'intervention").FontSize(14).Bold();
                col.Item().AlignRight().Text($"{r.StartedAt:dd/MM/yyyy}").FontColor(Muted);
                if (!string.IsNullOrWhiteSpace(r.ClientName)) col.Item().AlignRight().Text($"Client : {r.ClientName}");
                if (!string.IsNullOrWhiteSpace(r.ClientContact)) col.Item().AlignRight().Text(r.ClientContact).FontSize(8).FontColor(Muted);
            });
        });
    }

    private static void Title(ColumnDescriptor col, string text) =>
        col.Item().PaddingTop(4).Text(text).FontSize(13).Bold().FontColor(Accent);

    private static void Body(IContainer c, InterventionRecord r, bool analysis)
    {
        c.Column(col =>
        {
            col.Spacing(10);

            col.Item().Column(m =>
            {
                m.Item().Text(string.IsNullOrWhiteSpace(r.MachineTitle) ? r.Machine : r.MachineTitle).FontSize(13).Bold();
                m.Item().Text($"{r.Windows} · {r.Machine}").FontColor(Muted);
                if (!string.IsNullOrWhiteSpace(r.Problem))
                    m.Item().PaddingTop(4).Text(t => { t.Span("Motif de la visite : ").Bold(); t.Span(r.Problem); });
            });

            // État de santé avant / après
            col.Item().Row(row =>
            {
                row.Spacing(10);
                row.RelativeItem().Element(e => ScoreBox(e, analysis ? "État de santé" : "Avant", r.ScoreBefore));
                if (!analysis) row.RelativeItem().Element(e => ScoreBox(e, "Après", r.ScoreAfter));
                if (r.FreeSpaceBefore is long fb)
                    row.RelativeItem().Element(e => SpaceBox(e, fb, r.FreeSpaceAfter, r.FreedBytes, analysis));
            });

            // Ce qui a été fait / proposé
            if (!analysis)
            {
                Title(col, "Travaux réalisés");
                Actions(col, r.Actions, "Aucune opération de maintenance.");
                if (r.Fixed.Count > 0)
                {
                    Title(col, "Problèmes corrigés");
                    col.Item().Column(list =>
                    {
                        list.Spacing(3);
                        foreach (var f in r.Fixed)
                            list.Item().Row(row =>
                            {
                                row.ConstantItem(14).PaddingTop(3).Height(8).Width(8).Background(DiagnosticPdf.Color(Severity.Ok));
                                row.RelativeItem().Text(f.Title);
                            });
                    });
                }
            }
            else
            {
                Title(col, "Ce que nous pouvons faire");
                Actions(col, r.Proposals, "Aucune opération de maintenance nécessaire.");
            }

            // Tests
            if (r.StressVerdict is not null || r.BenchTotal is not null || r.DiskHealth.Count > 0)
            {
                Title(col, "Tests de fiabilité et de performances");
                col.Item().Border(1).BorderColor(Line).Padding(8).Column(t =>
                {
                    t.Spacing(4);
                    foreach (var d in r.DiskHealth) Kv(t, "Disque", d);
                    if (r.StressVerdict is not null)
                    {
                        t.Item().Row(row =>
                        {
                            row.ConstantItem(110).Text("Test de stabilité").FontColor(Muted);
                            row.RelativeItem().Text(r.StressVerdict).Bold().FontColor(DiagnosticPdf.Color(r.StressSeverity));
                        });
                        foreach (var l in r.StressLines.Take(6)) t.Item().PaddingLeft(110).Text(l).FontSize(8).FontColor(Muted);
                    }
                    if (r.BenchTotal is int total)
                        Kv(t, "Performances", $"score {total} (graphique {r.BenchGraphics}, processeur {r.BenchCpu}) — {r.BenchTier}");
                });
            }

            // Recommandations
            var remaining = r.Remaining;
            Title(col, analysis ? "Points relevés" : "Recommandations");
            if (remaining.Count == 0) col.Item().Text("Rien à signaler : l'ordinateur est en bon état.").FontColor(Muted);
            else
                col.Item().Column(list =>
                {
                    list.Spacing(6);
                    foreach (var p in remaining)
                        list.Item().Row(row =>
                        {
                            row.ConstantItem(14).PaddingTop(3).Height(8).Width(8).Background(DiagnosticPdf.Color(p.Severity));
                            row.RelativeItem().Column(cc =>
                            {
                                cc.Item().Text(p.Title).Bold();
                                if (!string.IsNullOrWhiteSpace(p.Suggestion)) cc.Item().Text("→ " + p.Suggestion).FontSize(9);
                            });
                        });
                });

            if (!string.IsNullOrWhiteSpace(r.Notes))
            {
                Title(col, "Remarques du technicien");
                col.Item().Background(Soft).Padding(8).Text(r.Notes);
            }

            if (!string.IsNullOrWhiteSpace(r.HardwareSummary))
            {
                Title(col, "Configuration de l'ordinateur");
                col.Item().Border(1).BorderColor(Line).Padding(8).Column(hw =>
                {
                    foreach (var line in r.HardwareSummary.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                    {
                        var parts = line.TrimEnd('\r').Split(" : ", 2);
                        Kv(hw, parts[0], parts.Length > 1 ? parts[1] : "");
                    }
                });
            }

            if (!analysis)
                col.Item().PaddingTop(6).Text("Un point de restauration Windows a été créé avant toute modification, et chaque réglage modifié a été sauvegardé : tout peut être annulé.")
                    .FontSize(8).FontColor(Muted);
        });
    }

    private static void Kv(ColumnDescriptor col, string key, string value) =>
        col.Item().Row(row =>
        {
            row.ConstantItem(110).Text(key).FontColor(Muted);
            row.RelativeItem().Text(value);
        });

    private static void Actions(ColumnDescriptor col, IReadOnlyList<InterventionAction> actions, string empty)
    {
        if (actions.Count == 0) { col.Item().Text(empty).FontColor(Muted); return; }
        col.Item().Column(list =>
        {
            list.Spacing(4);
            foreach (var a in actions)
                list.Item().Row(row =>
                {
                    row.ConstantItem(14).PaddingTop(3).Height(8).Width(8).Background(DiagnosticPdf.Color(a.Severity));
                    row.RelativeItem().Column(cc =>
                    {
                        cc.Item().Text(a.Title).Bold();
                        if (!string.IsNullOrWhiteSpace(a.Result)) cc.Item().Text(a.Result).FontSize(9).FontColor(Muted);
                    });
                });
        });
    }

    private static void ScoreBox(IContainer c, string label, int? score)
    {
        c.Background(Soft).Border(1).BorderColor(Line).Padding(10).Column(s =>
        {
            s.Item().AlignCenter().Text(label).FontSize(9).FontColor(Muted);
            if (score is int v)
            {
                s.Item().AlignCenter().Text($"{v}").FontSize(28).Bold().FontColor(DiagnosticPdf.Color(HealthScore.Level(v)));
                s.Item().AlignCenter().Text("sur 100").FontSize(8).FontColor(Muted);
            }
            else s.Item().AlignCenter().Text("—").FontSize(28).FontColor(Muted);
        });
    }

    private static void SpaceBox(IContainer c, long before, long? after, long freed, bool analysis)
    {
        c.Background(Soft).Border(1).BorderColor(Line).Padding(10).Column(s =>
        {
            s.Item().AlignCenter().Text("Espace libre sur C:").FontSize(9).FontColor(Muted);
            s.Item().AlignCenter().Text(Units.FormatBytes(after ?? before)).FontSize(20).Bold();
            if (!analysis && freed > 0)
                s.Item().AlignCenter().Text($"+{Units.FormatBytes(freed)} libérés").FontSize(9).FontColor(DiagnosticPdf.Color(Severity.Ok));
            else if (analysis && freed > 0)
                s.Item().AlignCenter().Text($"{Units.FormatBytes(freed)} récupérables").FontSize(9).FontColor(Muted);
        });
    }
}
