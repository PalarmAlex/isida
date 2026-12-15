using System;
using ISIDA.Common;
using ISIDA.Gomeostas;
using ISIDA.Reflexes;
using ISIDA.Sensors;
using Xunit;

namespace Isida.Tests
{
  /// <summary>
  /// Регресс-тесты Слоя 1 ТЗ CadOps:
  /// <list type="bullet">
  /// <item>CadOpsChannel создаётся, читает DefaultCadPrimaries.tmp (стартовый словарь токенов),
  /// принимает токен и строит фразу в AuthoritativeMode (§2.1, §2.2, §3.5).</item>
  /// <item>Разделение очистки образов по каналам (§2.3): очистка вербального канала не затирает
  /// командные образы (и наоборот); очистка CadOps — no-op, не задевает вербальные/командные.</item>
  /// </list>
  /// Интеграционный: использует живой движок из <see cref="EngineFixture"/>.
  /// </summary>
  [Collection("EngineIntegration")]
  public sealed class CadOpsChannelTests : EngineIntegrationTestBase
  {
    public CadOpsChannelTests(EngineFixture engine) : base(engine)
    {
      // SensorySystem в фикстуре инициализируется без связи с PerceptionImagesSystem;
      // для теста разделения очистки ставим зависимость явно (как в IsidaEngine, шаг 11).
      SensorySystem.Instance.SetDependentSystems(
          GeneticReflexesSystem.Instance, PerceptionImagesSystem.Instance);
    }

    #region CadOpsChannel: создание, первичники, авторитарный режим

    [Fact]
    public void CadOpsChannel_IsCreated_AndUsesAtomicTokens()
    {
      var ch = SensorySystem.Instance.CadOpsChannel;
      Assert.NotNull(ch);
      Assert.True(ch.UsesAtomicTokens);
      Assert.Same(SensorChannelOptions.CadOps, ch.Options);
    }

    [Fact]
    public void CadOpsChannel_LoadsDefaultPrimaries_FromFile()
    {
      var ch = SensorySystem.Instance.CadOpsChannel;
      // Стартовый словарь (§2.2) должен быть загружен из DefaultCadPrimaries.tmp.
      Assert.True(ch.HasPrimaryToken("cad.sketch.create"));
      Assert.True(ch.HasPrimaryToken("cad.feature.extrude"));
      Assert.True(ch.HasPrimaryToken("cad.feature.cut"));
      Assert.True(ch.HasPrimaryToken("cad.plane.front"));
      Assert.True(ch.HasPrimaryToken("cad.dir.normal"));
      // Токен вне словаря не принимается.
      Assert.False(ch.HasPrimaryToken("cad.unknown.token"));
    }

    [Fact]
    public void CadOpsChannel_AuthoritativeMode_BuildsPhraseFromTokens()
    {
      var ch = SensorySystem.Instance.CadOpsChannel;
      bool originalMode = ch.AuthoritativeMode;
      ch.AuthoritativeMode = true;
      try
      {
        const string text = "cad.sketch.create cad.plane.front";
        ch.ProcessText(text);

        // Слова из словаря должны попасть в дерево токенов.
        Assert.True(ch.WordExists("cad.sketch.create"));
        Assert.True(ch.WordExists("cad.plane.front"));

        // Фраза из двух токенов строится в дереве паттернов (CadOpPhrases).
        int phraseId = ch.FindPhraseId(text);
        Assert.NotEqual(0, phraseId);
        Assert.True(ch.PhraseExists(text));
      }
      finally
      {
        ch.AuthoritativeMode = originalMode;
      }
    }

    #endregion

    #region Разделение очистки образов по каналам (§2.3)

    [Fact]
    public void ClearVerbalChannel_DoesNotClearCommandPatternImages()
    {
      // Образ с вербальной фразой И командным паттерном одновременно.
      int phraseSeed = Engine.NextSeed();
      int commandSeed = Engine.NextSeed();
      int imageId = Images.AddPerceptionImage(
          new System.Collections.Generic.List<int>(),
          new System.Collections.Generic.List<int> { phraseSeed },
          0,
          new System.Collections.Generic.List<int> { commandSeed });
      Assert.True(imageId > 0);

      var verbal = SensorySystem.Instance.VerbalChannel;
      int stage = AppGlobalState.EvolutionStage;
      AppGlobalState.EvolutionStage = 0; // ClearAllTrees разрешён только в стадии 0
      try
      {
        verbal.ClearAllTrees();
      }
      finally
      {
        AppGlobalState.EvolutionStage = stage;
      }

      var image = Images.GetPerceptionImageById(imageId);
      Assert.NotNull(image);
      Assert.Empty(image.PhraseIdList);              // вербальные очищены
      Assert.Contains(commandSeed, image.CommandPatternIdList); // командные НЕ затронуты
    }

    [Fact]
    public void ClearCommandChannel_DoesNotClearVerbalPhraseImages()
    {
      int phraseSeed = Engine.NextSeed();
      int commandSeed = Engine.NextSeed();
      int imageId = Images.AddPerceptionImage(
          new System.Collections.Generic.List<int>(),
          new System.Collections.Generic.List<int> { phraseSeed },
          0,
          new System.Collections.Generic.List<int> { commandSeed });
      Assert.True(imageId > 0);

      var command = SensorySystem.Instance.CommandChannel;
      int stage = AppGlobalState.EvolutionStage;
      AppGlobalState.EvolutionStage = 0;
      try
      {
        command.ClearAllTrees();
      }
      finally
      {
        AppGlobalState.EvolutionStage = stage;
      }

      var image = Images.GetPerceptionImageById(imageId);
      Assert.NotNull(image);
      Assert.Empty(image.CommandPatternIdList);      // командные очищены
      Assert.Contains(phraseSeed, image.PhraseIdList); // вербальные НЕ затронуты
    }

    [Fact]
    public void ClearCadOpsChannel_DoesNotClearAnyImages()
    {
      int phraseSeed = Engine.NextSeed();
      int commandSeed = Engine.NextSeed();
      int imageId = Images.AddPerceptionImage(
          new System.Collections.Generic.List<int>(),
          new System.Collections.Generic.List<int> { phraseSeed },
          0,
          new System.Collections.Generic.List<int> { commandSeed });
      Assert.True(imageId > 0);

      var cadOps = SensorySystem.Instance.CadOpsChannel;
      int stage = AppGlobalState.EvolutionStage;
      AppGlobalState.EvolutionStage = 0;
      try
      {
        cadOps.ClearAllTrees(); // no-op для образов восприятия (§2.3)
      }
      finally
      {
        AppGlobalState.EvolutionStage = stage;
      }

      var image = Images.GetPerceptionImageById(imageId);
      Assert.NotNull(image);
      Assert.Contains(phraseSeed, image.PhraseIdList);        // вербальные целы
      Assert.Contains(commandSeed, image.CommandPatternIdList); // командные целы
    }

    #endregion
  }
}