using Medgeek.Core;
using Medgeek.Core.Diagnostics;
using Medgeek.Core.Settings;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Medgeek.Reporting;

/// <summary>
/// Rapport de diagnostic PDF destiné au client : clair, sans jargon en premier plan,
/// les détails techniques en petit sous chaque point.
/// </summary>
public static class DiagnosticPdf
{
    static DiagnosticPdf()
    {
        // CLIC 58 est éligible à la licence Community (chiffre d'affaires < 1 M$)
        QuestPDF.Settings.License = LicenseType.Community;
    }

    private const string Ink = "#1F2328";
    private const string Muted = "#6B7280";
    private const string Line = "#E5E7EB";
    private const string Accent = "#159A8C";

    public static string Color(Severity s) => s switch
    {
        Severity.Ok => "#2E9E4F",
        Severity.Warning => "#D9860B",
        Severity.Critical => "#D93A30",
        Severity.Info => "#3B7DD8",
        _ => "#9AA0A6",
    };

    private static string Label(Severity s) => s switch
    {
        Severity.Ok => "OK",
        Severity.Warning => "À surveiller",
        Severity.Critical => "Urgent",
        Severity.Info => "Info",
        _ => "Non vérifié",
    };

    /// <summary>Génère le PDF.</summary>
    /// <param name="logoPath">Logo de l'entreprise (PNG/JPG), facultatif.</param>
    public static void Generate(DiagnosticReport report, CompanyInfo company, string? logoPath, string outputPath)
    {
        byte[]? logo = null;
        if (!string.IsNullOrWhiteSpace(logoPath) && File.Exists(logoPath))
        {
            try { logo = File.ReadAllBytes(logoPath); } catch { logo = null; }
        }

        Document.Create(doc =>
        {
            doc.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(36);
                page.DefaultTextStyle(t => t.FontSize(10).FontColor(Ink));

                page.Header().Element(c => Header(c, report, company, logo));
                page.Content().PaddingVertical(14).Element(c => Body(c, report));
                page.Footer().AlignCenter().Text(t =>
                {
                    t.DefaultTextStyle(s => s.FontSize(8).FontColor(Muted));
                    t.Span($"Rapport établi par {company.Name} avec Medgeek — page ");
                    t.CurrentPageNumber();
                    t.Span(" / ");
                    t.TotalPages();
                });
            });
        }).GeneratePdf(outputPath);
    }

    private static void Header(IContainer c, DiagnosticReport r, CompanyInfo company, byte[]? logo)
    {
        c.BorderBottom(2).BorderColor(Accent).PaddingBottom(10).Row(row =>
        {
            row.RelativeItem().Row(left =>
            {
                if (logo is not null)
                    left.ConstantItem(60).Height(50).Image(logo).FitArea();
                left.RelativeItem().PaddingLeft(logo is null ? 0 : 10).Column(col =>
                {
                    col.Item().Text(company.Name).FontSize(16).Bold().FontColor(Accent);
                    foreach (var line in new[] { company.Address, company.Phone, company.Email, company.Website })
                        if (!string.IsNullOrWhiteSpace(line))
                            col.Item().Text(line).FontSize(8).FontColor(Muted);
                    if (!string.IsNullOrWhiteSpace(company.Siret))
                        col.Item().Text($"SIRET {company.Siret}").FontSize(8).FontColor(Muted);
                });
            });
            row.ConstantItem(200).AlignRight().Column(col =>
            {
                col.Item().AlignRight().Text("Rapport de diagnostic").FontSize(14).Bold();
                col.Item().AlignRight().Text($"{r.StartedAt:dd/MM/yyyy à HH:mm}").FontColor(Muted);
                if (!string.IsNullOrWhiteSpace(r.ClientName))
                    col.Item().AlignRight().Text($"Client : {r.ClientName}");
            });
        });
    }

    private static void Body(IContainer c, DiagnosticReport r)
    {
        c.Column(col =>
        {
            col.Spacing(12);

            // Ordinateur
            col.Item().Column(m =>
            {
                m.Item().Text(r.MachineTitle).FontSize(13).Bold();
                m.Item().Text($"{r.WindowsVersion} · {r.ComputerName}").FontColor(Muted);
            });

            // Score
            var score = r.Score;
            var level = HealthScore.Level(score);
            col.Item().Background("#F6F8FA").Border(1).BorderColor(Line).Padding(12).Row(row =>
            {
                row.ConstantItem(90).AlignMiddle().Column(s =>
                {
                    s.Item().AlignCenter().Text($"{score}").FontSize(30).Bold().FontColor(Color(level));
                    s.Item().AlignCenter().Text("sur 100").FontSize(8).FontColor(Muted);
                });
                row.RelativeItem().AlignMiddle().PaddingLeft(10).Column(s =>
                {
                    s.Item().Text(HealthScore.Verdict(score)).FontSize(12).Bold();
                    var crit = r.Problems.Count(p => p.Severity == Severity.Critical);
                    var warn = r.Problems.Count(p => p.Severity == Severity.Warning);
                    s.Item().Text(crit + warn == 0
                        ? "Aucun problème détecté."
                        : $"{crit} point(s) urgent(s), {warn} point(s) à surveiller.").FontColor(Muted);
                });
            });

            // Points à traiter
            col.Item().Text("Points à traiter").FontSize(13).Bold().FontColor(Accent);
            if (r.Problems.Count == 0)
            {
                col.Item().Text("Rien à signaler.").FontColor(Muted);
            }
            else
            {
                col.Item().Column(list =>
                {
                    list.Spacing(8);
                    foreach (var p in r.Problems)
                        list.Item().Element(e => FindingBlock(e, p, showSuggestion: true));
                });
            }

            // Détail par rubrique
            col.Item().PageBreak();
            col.Item().Text("Détail des vérifications").FontSize(13).Bold().FontColor(Accent);
            foreach (var section in r.Sections)
            {
                col.Item().Column(sec =>
                {
                    sec.Spacing(4);
                    sec.Item().BorderBottom(1).BorderColor(Line).PaddingBottom(3).Row(h =>
                    {
                        h.ConstantItem(12).AlignMiddle().Height(9).Width(9).Background(Color(section.Worst));
                        h.RelativeItem().Text(section.Title).FontSize(11).Bold();
                        h.ConstantItem(80).AlignRight().Text(Label(section.Worst)).FontSize(8).FontColor(Color(section.Worst));
                    });
                    foreach (var f in section.Findings.OrderByDescending(f => f.Severity))
                        sec.Item().PaddingLeft(12).Element(e => FindingBlock(e, f, showSuggestion: false));
                });
            }

            // Matériel
            if (!string.IsNullOrWhiteSpace(r.HardwareSummary))
            {
                col.Item().Text("Configuration de l'ordinateur").FontSize(13).Bold().FontColor(Accent);
                col.Item().Border(1).BorderColor(Line).Padding(8).Column(hw =>
                {
                    foreach (var line in r.HardwareSummary.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                    {
                        var parts = line.TrimEnd('\r').Split(" : ", 2);
                        hw.Item().Row(row =>
                        {
                            row.ConstantItem(110).Text(parts[0]).FontColor(Muted);
                            row.RelativeItem().Text(parts.Length > 1 ? parts[1] : "");
                        });
                    }
                });
            }
        });
    }

    private static void FindingBlock(IContainer c, Finding f, bool showSuggestion)
    {
        c.Row(row =>
        {
            row.ConstantItem(14).PaddingTop(3).Height(8).Width(8).Background(Color(f.Severity));
            row.RelativeItem().Column(col =>
            {
                var title = col.Item().Text(f.Title);
                if (showSuggestion || f.Severity >= Severity.Warning) title.Bold();
                if (showSuggestion && !string.IsNullOrWhiteSpace(f.Suggestion))
                    col.Item().Text($"→ {f.Suggestion}");
                if (!string.IsNullOrWhiteSpace(f.Detail))
                    col.Item().Text(f.Detail).FontSize(8).FontColor(Muted);
                if (!showSuggestion && f.Severity >= Severity.Warning && !string.IsNullOrWhiteSpace(f.Suggestion))
                    col.Item().Text($"→ {f.Suggestion}").FontSize(8);
            });
        });
    }
}
