using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

public class ConfigTests
{
    [Test]
    public void EmptyJson_ReturnsDefaults()
    {
        var c = Config.FromJson("");
        Assert.AreEqual(100, c.moneyPerRound);
        Assert.AreEqual(6, c.tutorialSteps.Length);
        Assert.AreEqual("Öffnen", c.texts.openDoor);
        // a missing or broken config must never show debug tools to participants
        Assert.IsFalse(c.debugTools);
    }

    [Test]
    public void InvalidJson_ReturnsDefaults()
    {
        LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("Invalid config"));
        var c = Config.FromJson("{ not json");
        Assert.AreEqual(85, c.npcAcceptMaxPlayerKeeps);
    }

    [Test]
    public void PartialJson_KeepsDefaultsForMissingFields()
    {
        var c = Config.FromJson("{ \"turnAngle\": 30, \"texts\": { \"accept\": \"Ja\" } }");
        Assert.AreEqual(30f, c.turnAngle);
        Assert.AreEqual(5, c.splitStep);
        Assert.AreEqual("Ja", c.texts.accept);
        Assert.AreEqual("Ablehnen", c.texts.reject);
        Assert.AreEqual(6, c.tutorialSteps.Length);
    }

    [Test]
    public void StreamingAssetsConfig_Parses()
    {
        string json = File.ReadAllText(Path.Combine(Application.streamingAssetsPath, "config.json"));
        var c = Config.FromJson(json);
        Assert.IsNotEmpty(c.version);
        Assert.IsNotEmpty(c.tutorialSteps);
        foreach (var step in c.tutorialSteps)
        {
            CollectionAssert.Contains(new[] { TutorialStep.TurnLeft, TutorialStep.TurnRight, TutorialStep.TurnAround, TutorialStep.Jump,
                TutorialStep.Crouch, TutorialStep.CrouchJump }, step.action);
            Assert.IsNotEmpty(step.textEn);
            Assert.Greater(step.count, 0);
        }
        StringAssert.Contains("{pid}", c.returnUrlTemplate);
        StringAssert.Contains("{lang}", c.returnUrlTemplate);
    }

    [Test]
    public void UseLanguage_SwitchesTextsAndStepsToEnglish()
    {
        var c = Config.FromJson("{ \"textsEn\": { \"accept\": \"Accept\" }, \"tutorialSteps\": [ { \"text\": \"Springen\", \"textEn\": \"Jump\", \"action\": \"jump\" } ] }");
        c.UseLanguage("DE");
        Assert.AreEqual("Annehmen", c.texts.accept);
        c.UseLanguage("EN");
        Assert.AreEqual("Accept", c.texts.accept);
        Assert.AreEqual("Jump", c.tutorialSteps[0].text);
    }

    [Test]
    public void SpeciesId_MapsSpeciesValue_AndHandlesOutOfRange()
    {
        var c = Config.FromJson("{ \"species\": [\"a\", \"b\", \"c\", \"d\"] }");
        Assert.AreEqual("a", c.SpeciesId(1));
        Assert.AreEqual("d", c.SpeciesId(4));
        Assert.AreEqual("", c.SpeciesId(0));
        Assert.AreEqual("", c.SpeciesId(5));
        Assert.AreEqual("humanWhite_big", new Config().SpeciesId(1));
        Assert.AreEqual("tiefling_small", new Config().SpeciesId(UrlParams.SpeciesCount));
    }
}
