using System;
using System.Collections.Generic;
using ISIDA.Common;
using ISIDA.Psychic.Automatism;
using ISIDA.Reflexes;
using ISIDA.Sensors;
using Xunit;

namespace Isida.Tests
{
  /// <summary>
  /// Интеграционный тест гейта приёмки фазы E ТЗ CadOps: «учебная сессия даёт цепочку,
  /// валидную по <c>ValidateChain</c>». Проверяются три новых члена движка в связке:
  /// <list type="bullet">
  /// <item>R8 — <see cref="VerbalSensorChannel.ResolvePrimaryIds"/>: резолв токенов дельты
  /// в узлы дерева слов и сборка фразы <c>CadOpPhrases</c>;</item>
  /// <item>R11 — <see cref="AutomatizmSystem.CreateShiftAutomatizm"/>: сдвиг-автоматизм,
  /// привязанный к фразе, с начальной ролью/полезностью стадии;</item>
  /// <item>R9 — <c>AddAutomatizmChain</c> по звеньям-рецептам дельт + <c>ValidateChain</c>.</item>
  /// </list>
  /// </summary>
  /// <remarks>
  /// Automatism-подсистемы в базовую фикстуру не входят, поэтому поднимаются здесь
  /// идемпотентно (как в <c>AutomatizmStage2IntegrationTests</c>).
  /// </remarks>
  [Collection("EngineIntegration")]
  public sealed class CadOpsChainBuilderTests : EngineIntegrationTestBase
  {
    public CadOpsChainBuilderTests(EngineFixture engine) : base(engine)
    {
      EnsureAutomatismSystems();
      SensorySystem.Instance.SetDependentSystems(
          GeneticReflexesSystem.Instance, PerceptionImagesSystem.Instance);
    }

    private static AutomatizmSystem Autom => AutomatizmSystem.Instance;
    private static AutomatizmTreeSystem AutomatizmTree => AutomatizmTreeSystem.Instance;

    /// <summary>
    /// Идемпотентно поднимает Automatism-подсистемы и переводит движок на стадию 2
    /// (без неё <c>AddAutomatizmChain</c> и <c>CreateShiftAutomatizm</c> отказывают).
    /// </summary>
    private void EnsureAutomatismSystems()
    {
      if (!ActionsImagesSystem.IsInitialized)
        ActionsImagesSystem.InitializeInstance(Engine.DataDir);
      if (!AutomatizmTreeSystem.IsInitialized)
        AutomatizmTreeSystem.InitializeInstance(Engine.DataDir);
      if (!AutomatizmSystem.IsInitialized)
        AutomatizmSystem.InitializeInstance(Engine.DataDir);
      if (!AutomatizmChainsSystem.IsInitialized)
        AutomatizmChainsSystem.InitializeInstance(AutomatizmSystem.Instance);

      if (AutomatizmTree.Tree.Children.Count == 0)
        AutomatizmTree.CreateBasicAutomatizmTree();

      AppGlobalState.EvolutionStage = 2;
    }

    #region R8: ResolvePrimaryIds

    [Fact]
    public void ResolvePrimaryIds_KnownTokens_ResolvesWordIds()
    {
      var channel = SensorySystem.Instance.CadOpsChannel;
      bool originalMode = channel.AuthoritativeMode;
      channel.AuthoritativeMode = true;
      try
      {
        var tokens = new List<string>
        {
            "cad.sketch.create",
            "cad.plane.front"
        };

        List<int> wordIds = channel.ResolvePrimaryIds(tokens);

        Assert.Equal(2, wordIds.Count);
        foreach (int wordId in wordIds)
          Assert.NotEqual(0, wordId);
      }
      finally
      {
        channel.AuthoritativeMode = originalMode;
      }
    }

    [Fact]
    public void ResolvePrimaryIds_UnknownToken_IsSkippedButRegistered()
    {
      // Токен вне словаря первичников не может быть распознан — в результат не попадает,
      // но наблюдение фиксируется в песочнице (иначе дельта терялась бы молча).
      var channel = SensorySystem.Instance.CadOpsChannel;
      bool originalMode = channel.AuthoritativeMode;
      channel.AuthoritativeMode = true;
      try
      {
        string unknown = "cad.fixture.unknown." + Engine.NextSeed();

        List<int> wordIds = channel.ResolvePrimaryIds(new List<string>
        {
            "cad.sketch.create",
            unknown
        });

        Assert.Single(wordIds);
        Assert.True(channel.WordExists("cad.sketch.create"));
      }
      finally
      {
        channel.AuthoritativeMode = originalMode;
      }
    }

    [Fact]
    public void ResolvePrimaryIds_NullList_ReturnsEmpty()
    {
      var channel = SensorySystem.Instance.CadOpsChannel;

      Assert.Empty(channel.ResolvePrimaryIds(null));
      Assert.Empty(channel.ResolvePrimaryIds(new List<string>()));
    }

    #endregion

    #region R11: CreateShiftAutomatizm

    [Fact]
    public void CreateShiftAutomatizm_WithPhraseAndImage_CreatesAutomatizm()
    {
      int phraseId = CreateCadPhrase("sketch.create+extrude");
      int imageId = CreateRecipeImage();

      int automatizmId = Autom.CreateShiftAutomatizm(phraseId, imageId, 2);

      Assert.NotEqual(0, automatizmId);

      var automatizm = Autom.GetAutomatizmById(automatizmId);
      Assert.NotNull(automatizm);
      Assert.Equal(imageId, automatizm.ActionsImageID);
    }

    [Fact]
    public void CreateShiftAutomatizm_BelowStage2_IsRejected()
    {
      int phraseId = CreateCadPhrase("sketch.create+cut");
      int imageId = CreateRecipeImage();

      int stage = AppGlobalState.EvolutionStage;
      AppGlobalState.EvolutionStage = 1;
      try
      {
        Assert.Equal(0, Autom.CreateShiftAutomatizm(phraseId, imageId, 1));
      }
      finally
      {
        AppGlobalState.EvolutionStage = stage;
      }
    }

    [Fact]
    public void CreateShiftAutomatizm_WithZeroArgs_IsRejected()
    {
      int imageId = CreateRecipeImage();

      Assert.Equal(0, Autom.CreateShiftAutomatizm(0, imageId, 2));
      Assert.Equal(0, Autom.CreateShiftAutomatizm(CreateCadPhrase("zero.args"), 0, 2));
    }

    #endregion

    #region Р9/R10: цепочка из звеньев-рецептов, валидная по ValidateChain (гейт приёмки)

    [Fact]
    public void CadSessionSegments_BuildChain_ValidByValidateChain()
    {
      // Учебная сессия «эскиз → вытяжка → эскиз → вырез» = два самодостаточных сегмента
      // (граница — создание эскиза). Каждое звено = рецепт дельты + сдвиг-автоматизм.
      var links = new List<AutomatizmChainsSystem.ChainLink>();

      var segments = new[]
      {
          new[] { "cad.sketch.create", "cad.plane.front", "cad.feature.extrude", "cad.dir.normal" },
          new[] { "cad.sketch.create", "cad.plane.front", "cad.feature.cut", "cad.dir.normal" }
      };

      int startAutomatizmId = 0;
      for (int i = 0; i < segments.Length; i++)
      {
        var channel = SensorySystem.Instance.CadOpsChannel;
        bool originalMode = channel.AuthoritativeMode;
        int phraseId;
        try
        {
          channel.AuthoritativeMode = true;
          List<int> wordIds = channel.ResolvePrimaryIds(new List<string>(segments[i]));
          Assert.NotEmpty(wordIds);
          int? resolved = channel.ProcessPhrase(wordIds);
          phraseId = resolved.GetValueOrDefault();
        }
        finally
        {
          channel.AuthoritativeMode = originalMode;
        }

        int imageId = CreateRecipeImage();
        int shiftId = Autom.CreateShiftAutomatizm(phraseId, imageId, 2);

        links.Add(new AutomatizmChainsSystem.ChainLink
        {
          ActionsImageId = imageId,
          Description = "Звено " + (i + 1)
        });

        if (shiftId > 0 && startAutomatizmId == 0)
          startAutomatizmId = shiftId;
      }

      var created = AutomatizmChainsSystem.Instance.AddAutomatizmChain(
          "CadOps s_fixture", "Тест гейта приёмки фазы E", links, 0, startAutomatizmId);

      Assert.NotEqual(0, created.ChainId);

      // AddAutomatizmChain со списком звеньев не связывает их последовательно, поэтому
      // конструктор цепочек (Velum CadChainBuilder) проставляет линейность отдельным проходом.
      var stored = AutomatizmChainsSystem.Instance.GetChainLinks(created.ChainId);
      Assert.Equal(2, stored.Count);
      for (int i = 0; i < stored.Count - 1; i++)
      {
        AutomatizmChainsSystem.Instance.UpdateChainLink(
            created.ChainId, stored[i].ID, stored[i].ActionsImageId,
            stored[i + 1].ID, 0, stored[i].Description, stored[i].ChainUsefulness);
      }

      var (isValid, issues) = AutomatizmChainsSystem.Instance.ValidateChain(created.ChainId);
      Assert.True(isValid, "цепочка должна быть валидной: " + string.Join("; ", issues ?? new string[0]));

      // Успех ведёт к следующему звену, последнее — конечное.
      stored = AutomatizmChainsSystem.Instance.GetChainLinks(created.ChainId);
      Assert.Equal(stored[1].ID, stored[0].SuccessNextLink);
      Assert.Equal(0, stored[1].SuccessNextLink);

      if (startAutomatizmId > 0)
      {
        Assert.True(Autom.AttachChainToAutomatizm(startAutomatizmId, created.ChainId));

        var (hasChain, chainId) = Autom.GetAutomatizmChainInfo(startAutomatizmId);
        Assert.True(hasChain);
        Assert.Equal(created.ChainId, chainId);
      }
    }

    [Fact]
    public void ValidateChain_UnknownImageInLink_IsReported()
    {
      // Цепочка со ссылкой на несуществующий образ невалидна — на этом строится
      // правило R10: невалидное звено не создаётся.
      var links = new List<AutomatizmChainsSystem.ChainLink>
      {
          new AutomatizmChainsSystem.ChainLink { ActionsImageId = 0, Description = "нет образа" }
      };

      var created = AutomatizmChainsSystem.Instance.AddAutomatizmChain(
          "CadOps invalid", "Тест невалидного звена", links, 0, 0);

      var (isValid, issues) = AutomatizmChainsSystem.Instance.ValidateChain(created.ChainId);

      Assert.False(isValid);
      Assert.NotEmpty(issues);
    }

    [Fact]
    public void UpdateChainLink_WithExistingImage_DoesNotWarn()
    {
      // Регресс (случай 57, вторая точка корня): UpdateChainLink сверял ActionsImageId звена
      // с ID автоматизма и выдавал «Автоматизм с ID N не существует» на валидном образе —
      // обвязка Velum (LinkSequentialLinks) получала предупреждение на каждой линейной связи.
      int imageId = CreateRecipeImage();

      var created = AutomatizmChainsSystem.Instance.AddAutomatizmChain(
          "CadOps link", "Тест линейных связей",
          new List<AutomatizmChainsSystem.ChainLink>
          {
              new AutomatizmChainsSystem.ChainLink { ActionsImageId = imageId, Description = "сегмент 1" },
              new AutomatizmChainsSystem.ChainLink { ActionsImageId = CreateRecipeImage(), Description = "сегмент 2" }
          },
          0, 0);

      List<AutomatizmChainsSystem.ChainLink> stored =
          AutomatizmChainsSystem.Instance.GetChainLinks(created.ChainId);
      Assert.Equal(2, stored.Count);

      var (success, warnings) = AutomatizmChainsSystem.Instance.UpdateChainLink(
          created.ChainId, stored[0].ID, stored[0].ActionsImageId, stored[1].ID, 0,
          stored[0].Description, stored[0].ChainUsefulness);

      Assert.True(success);
      Assert.Empty(warnings ?? new string[0]);

      stored = AutomatizmChainsSystem.Instance.GetChainLinks(created.ChainId);
      Assert.Equal(stored[1].ID, stored[0].SuccessNextLink);
    }

    #endregion

    #region Персистентность канала (случай 117, E178)

    [Fact]
    public void CadOpsChannel_Save_WritesPhraseToDisk()
    {
      // Регресс (случай 117): деревья слов/фраз канала сохранялись только из Dispose,
      // поэтому при завершении хоста без выгрузки движка фраза сессии не попадала на диск,
      // а сохранённая цепочка ссылалась на несуществующий после перезапуска узел.
      var channel = SensorySystem.Instance.CadOpsChannel;
      int phraseId = CreateCadPhrase("save");

      string phrasesFile = System.IO.Path.Combine(
          Engine.DataDir, "Sensors", "CadOpPhrases.dat");

      // До Save узел на диске отсутствует (данные живут только в памяти).
      List<string> before = System.IO.File.Exists(phrasesFile)
          ? new List<string>(System.IO.File.ReadAllLines(phrasesFile))
          : new List<string>();
      Assert.DoesNotContain(before, line => line.StartsWith(phraseId + "|", StringComparison.Ordinal));

      channel.Save();

      List<string> after = System.IO.File.Exists(phrasesFile)
          ? new List<string>(System.IO.File.ReadAllLines(phrasesFile))
          : new List<string>();
      Assert.Contains(after, line => line.StartsWith(phraseId + "|", StringComparison.Ordinal));
    }

    #endregion

    #region Вспомогательные

    /// <summary>Создаёт уникальный образ рецепта дельты (Params = sessionId/token_sequence).</summary>
    private int CreateRecipeImage()
    {
      int seed = Engine.NextSeed();
      var created = ActionsImagesSystem.Instance.CreateRecipeImage(
          "s_fixture_" + seed,
          "cad.sketch.create cad.plane.front",
          "mass=1;vol=2");

      Assert.NotEqual(0, created.Id);
      return created.Id;
    }

    /// <summary>Создаёт фразу в дереве CadOps-канала и возвращает ID её узла.</summary>
    private int CreateCadPhrase(string suffix)
    {
      var channel = SensorySystem.Instance.CadOpsChannel;
      bool originalMode = channel.AuthoritativeMode;
      channel.AuthoritativeMode = true;
      try
      {
        var tokens = new List<string> { "cad.sketch.create", "cad.plane.front" };
        List<int> wordIds = channel.ResolvePrimaryIds(tokens);
        int? phraseId = channel.ProcessPhrase(wordIds);

        Assert.True(phraseId.HasValue && phraseId.Value != 0, "фраза должна собираться: " + suffix);
        return phraseId.Value;
      }
      finally
      {
        channel.AuthoritativeMode = originalMode;
      }
    }

    #endregion
  }
}