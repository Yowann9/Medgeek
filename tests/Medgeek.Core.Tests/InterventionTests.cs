using Medgeek.Core.Intervention;
using Xunit;

namespace Medgeek.Core.Tests;

public class InterventionTests
{
    [Fact]
    public void Nom_de_dossier()
    {
        var d = new DateTime(2026, 12, 9, 14, 5, 0);
        Assert.Equal("Dupont Jean_2026-12-09_1405", InterventionRecord.FolderName("Dupont Jean", d));
        Assert.Equal("Client_2026-12-09_1405", InterventionRecord.FolderName("  ", d));
        Assert.Equal("M_ Martin _ fils_2026-12-09_1405", InterventionRecord.FolderName("M: Martin / fils", d));
    }

    [Fact]
    public void Problemes_corriges_et_restants()
    {
        var r = new InterventionRecord
        {
            ProblemsBefore =
            [
                new("a", Severity.Critical, "Disque presque plein", null),
                new("b", Severity.Warning, "Démarrage lent", "Retirer des programmes"),
            ],
        };
        Assert.Empty(r.Fixed);
        Assert.Equal(2, r.Remaining.Count);
        r.ScoreAfter = 90;
        r.ProblemsAfter = [new("b", Severity.Warning, "Démarrage lent", "Retirer des programmes")];
        Assert.Equal("a", Assert.Single(r.Fixed).Id);
        Assert.Equal("b", Assert.Single(r.Remaining).Id);
    }

    [Fact]
    public void Serialisation()
    {
        var r = new InterventionRecord { ClientName = "Mme Durand", Mode = InterventionMode.AnalyseSeule, ScoreBefore = 64, Folder = "x" };
        r.Actions.Add(new("Nettoyage", "2 Go libérés", Severity.Ok));
        var json = r.Serialize();
        Assert.Contains("AnalyseSeule", json);
        Assert.DoesNotContain("\"Folder\"", json);
        var back = InterventionRecord.Deserialize(json)!;
        Assert.Equal("Mme Durand", back.ClientName);
        Assert.Equal(InterventionMode.AnalyseSeule, back.Mode);
        Assert.Equal(64, back.ScoreBefore);
        Assert.Equal("2 Go libérés", Assert.Single(back.Actions).Result);
    }
}
