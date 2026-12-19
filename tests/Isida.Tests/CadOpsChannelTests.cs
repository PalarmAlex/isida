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
  /// <item>Разделение очистки образов по каналам (§2.3, ревизия 6.5 R6/R3): очистка CadOps-канала
  /// удаляет только образы канала ChannelId=CadOps, образы других каналов не затрагиваются.</item>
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

    [Fact]
    public void CadOpsTokenBridge_PushesTokens_AndCreatesCadOpChannelImage()
    {
      // Интеграция провода токенов (фаза B ТЗ CadOps): токены CAD-сессии пушатся в
      // CadOpsChannel в авторитарном режиме, фраза собирается в дерево CadOpPhrases,
      // и по распознанному узлу создаётся CAD-образ восприятия с ChannelId=CadOps (R6/Q9).
      // Дедупликация защищает от дублей при повторном пуше той же последовательности.
      var ch = SensorySystem.Instance.CadOpsChannel;
      bool originalMode = ch.AuthoritativeMode;
      ch.AuthoritativeMode = true;
      try
      {
        // Токены одной операции «эскиз на front» (порядок — как в CadLogTokenizer).
        var tokens = new System.Collections.Generic.List<string>
        {
            "cad.sketch.create",
            "cad.plane.front"
        };

        // Провод: push токенов → ProcessPhrase → ID узла.
        var wordIds = new System.Collections.Generic.List<int>();
        foreach (string token in tokens)
        {
          int? wordId = ch.ProcessWord(token);
          Assert.True(wordId.HasValue, "токен должен приниматься в авторитарном режиме: " + token);
          wordIds.Add(wordId.Value);
        }

        int? phraseId = ch.ProcessPhrase(wordIds);
        Assert.True(phraseId.HasValue && phraseId.Value != 0, "фраза должна собираться в дерево CadOpPhrases");

        // Создание CAD-образа по узлу (ChannelId=CadOps).
        int imageId = Images.AddPerceptionImage(
            new System.Collections.Generic.List<int>(),
            new System.Collections.Generic.List<int> { phraseId.Value },
            0,
            null,
            PerceptionImagesSystem.PerceptionChannel.CadOps);
        Assert.True(imageId > 0);

        var image = Images.GetPerceptionImageById(imageId);
        Assert.NotNull(image);
        Assert.Equal(PerceptionImagesSystem.PerceptionChannel.CadOps, image.ChannelId);
        Assert.Contains(phraseId.Value, image.PhraseIdList);

        // Повторный пуш той же последовательности → тот же узел → дедупликация образа.
        var wordIds2 = new System.Collections.Generic.List<int>();
        foreach (string token in tokens)
          wordIds2.Add(ch.ProcessWord(token).Value);
        int? phraseId2 = ch.ProcessPhrase(wordIds2);
        Assert.Equal(phraseId.Value, phraseId2.Value);

        int imageId2 = Images.AddPerceptionImage(
            new System.Collections.Generic.List<int>(),
            new System.Collections.Generic.List<int> { phraseId2.Value },
            0,
            null,
            PerceptionImagesSystem.PerceptionChannel.CadOps);
        Assert.Equal(imageId, imageId2); // дедупликация — тот же образ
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
    public void ClearCadOpsChannel_RemovesOnlyCadOpsChannelImages()
    {
      // С ревизии 6.5 (R6/R3) CAD-образы — отдельный канал (ChannelId=CadOps): очистка
      // CadOps-канала удаляет образы этого канала, образы других каналов целы.
      int cadPhraseSeed = Engine.NextSeed();
      int verbalPhraseSeed = Engine.NextSeed();

      // CAD-образ: CadPhraseId = узел CadOpPhrases, ChannelId = CadOps, PhraseIdList пуст (PLAN-4 D21).
      int cadImageId = Images.AddPerceptionImage(
          new System.Collections.Generic.List<int>(),
          new System.Collections.Generic.List<int>(),
          0,
          null,
          PerceptionImagesSystem.PerceptionChannel.CadOps,
          cadPhraseSeed);
      Assert.True(cadImageId > 0);

      // Вербальный образ того же PhraseId-семени, но другой канал — не должен удалиться.
      int verbalImageId = Images.AddPerceptionImage(
          new System.Collections.Generic.List<int>(),
          new System.Collections.Generic.List<int> { verbalPhraseSeed },
          0,
          null,
          PerceptionImagesSystem.PerceptionChannel.Verbal);
      Assert.True(verbalImageId > 0);

      Assert.NotNull(Images.GetPerceptionImageById(cadImageId));
      Assert.Equal(PerceptionImagesSystem.PerceptionChannel.CadOps,
          Images.GetPerceptionImageById(cadImageId).ChannelId);

      var cadOps = SensorySystem.Instance.CadOpsChannel;
      int stage = AppGlobalState.EvolutionStage;
      AppGlobalState.EvolutionStage = 0;
      try
      {
        cadOps.ClearAllTrees(); // channel-scoped cleanup: удаляет образы ChannelId=CadOps (R3)
      }
      finally
      {
        AppGlobalState.EvolutionStage = stage;
      }

      Assert.Null(Images.GetPerceptionImageById(cadImageId));                       // CAD-образ удалён
      Assert.NotNull(Images.GetPerceptionImageById(verbalImageId));                 // вербальный цел
      Assert.Contains(verbalPhraseSeed, Images.GetPerceptionImageById(verbalImageId).PhraseIdList);
    }

    #endregion

    #region PLAN-4 D21: CadPhraseId в образе восприятия

    [Fact]
    public void CadPerceptionImage_StoredInCadPhraseId_NotInPhraseIdList()
    {
      // D21: PhraseIdList остаётся чисто вербальным — CAD-узел идёт в отдельное поле CadPhraseId.
      // Иначе резолв имён (тултипы журнала) читает CAD-ID через вербальный канал и даёт мусор.
      int cadPhraseSeed = Engine.NextSeed();

      int imageId = Images.AddPerceptionImage(
          new System.Collections.Generic.List<int>(),
          new System.Collections.Generic.List<int>(),
          0,
          null,
          PerceptionImagesSystem.PerceptionChannel.CadOps,
          cadPhraseSeed);
      Assert.True(imageId > 0);

      var image = Images.GetPerceptionImageById(imageId);
      Assert.NotNull(image);
      Assert.Equal(cadPhraseSeed, image.CadPhraseId);
      Assert.Empty(image.PhraseIdList);
      Assert.Equal(PerceptionImagesSystem.PerceptionChannel.CadOps, image.ChannelId);
    }

    [Fact]
    public void CadPerceptionImage_DuplicateCadPhrase_ReturnsSameImageId()
    {
      // D21: дедуп CAD-образов по ChannelId + CadPhraseId — повторный вызов не плодит дубликат.
      int cadPhraseSeed = Engine.NextSeed();

      int firstId = Images.AddPerceptionImage(
          new System.Collections.Generic.List<int>(), new System.Collections.Generic.List<int>(),
          0, null, PerceptionImagesSystem.PerceptionChannel.CadOps, cadPhraseSeed);
      int secondId = Images.AddPerceptionImage(
          new System.Collections.Generic.List<int>(), new System.Collections.Generic.List<int>(),
          0, null, PerceptionImagesSystem.PerceptionChannel.CadOps, cadPhraseSeed);

      Assert.True(firstId > 0);
      Assert.Equal(firstId, secondId);
    }

    [Fact]
    public void CadPerceptionImage_DifferentCadPhrase_DifferentImageId()
    {
      // Разные CAD-фразы — разные образы (иначе дедуп схлопнет разные шаги сессии).
      int seedA = Engine.NextSeed();
      int seedB = Engine.NextSeed();

      int idA = Images.AddPerceptionImage(
          new System.Collections.Generic.List<int>(), new System.Collections.Generic.List<int>(),
          0, null, PerceptionImagesSystem.PerceptionChannel.CadOps, seedA);
      int idB = Images.AddPerceptionImage(
          new System.Collections.Generic.List<int>(), new System.Collections.Generic.List<int>(),
          0, null, PerceptionImagesSystem.PerceptionChannel.CadOps, seedB);

      Assert.True(idA > 0 && idB > 0);
      Assert.NotEqual(idA, idB);
    }

    [Fact]
    public void CadPerceptionImage_SamePhraseIdDifferentChannel_NotConfused()
    {
      // Кросс-канальная изоляция образов: одинаковый числовой ID в вербальном и CAD-поле —
      // разные образы (ChannelId различает), т.к. пространства ID разные.
      int seed = Engine.NextSeed();

      int verbalId = Images.AddPerceptionImage(
          new System.Collections.Generic.List<int>(), new System.Collections.Generic.List<int> { seed },
          0, null, PerceptionImagesSystem.PerceptionChannel.Verbal);
      int cadId = Images.AddPerceptionImage(
          new System.Collections.Generic.List<int>(), new System.Collections.Generic.List<int>(),
          0, null, PerceptionImagesSystem.PerceptionChannel.CadOps, seed);

      Assert.True(verbalId > 0 && cadId > 0);
      Assert.NotEqual(verbalId, cadId);
      Assert.Equal(0, Images.GetPerceptionImageById(verbalId).CadPhraseId);
      Assert.Equal(seed, Images.GetPerceptionImageById(cadId).CadPhraseId);
    }

    #endregion
  }
}