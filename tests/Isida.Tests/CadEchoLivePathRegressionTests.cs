using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ISIDA.Actions;
using ISIDA.Common;
using ISIDA.Gomeostas;
using ISIDA.Psychic;
using ISIDA.Psychic.Automatism;
using ISIDA.Reflexes;
using ISIDA.Sensors;
using Xunit;

namespace Isida.Tests
{
  /// <summary>
  /// Регрессионные тесты бага «курица и яйцо» CAD-эхо на стадии 2 (живой путь).
  /// <para>
  /// Сценарий (VELUM, стадия 2, деталь «пластина 100х50 толщиной 10»): оператор посылает вербальный
  /// стимул «пр» вместе с CadOps-токенами — стимул несёт cadPhraseId и рецепт-образ текущего шага
  /// (<see cref="InfluenceActionSystem.LastAppliedCadStepRecipeImageId"/>). Защита D27 в
  /// <see cref="AutomatizmTree.AutomatizmTreeActivation"/> отменяла активацию любого CAD-стимула,
  /// для которого в дереве нет узла с таким CadPhraseId, — а CAD-узлов на стадии 2 не создаёт
  /// никто (живой сдвиг — только стадия 3). В результате <c>AutomatizmNodeId=0</c>, весь блок
  /// выбора/создания автоматизмов в <see cref="PsychicSystem.SensorActivation"/> пропускался, и
  /// путь B-CAD в <see cref="PurposeGeneticImageSystem.GetAutomatizmByGeneticPurpose"/> (требующий
  /// вербального узла) оставался недостижимым. При повторной посылке с дедупом CadOps (хост
  /// обнуляет cadPhraseId/рецепт) создавался вместо CAD-эхо обычный вербальный эхо-автоматизм.
  /// </para>
  /// <para>
  /// Исправление: на стадии 2 при наличии вербальной части и CAD-рецепта шага
  /// <c>SensorActivation</c> активирует дерево вербальными условиями (cadId=0 — wildcard 9-го
  /// уровня), а cadPhraseId оставляет только для диагностики. Тесты прогоняют живой путь целиком:
  /// <c>ApplyMultipleInfluenceActions</c> → <c>PhraseStimulusActivated</c> →
  /// <c>ReflexesActivator.ActiveFromPhrase</c> → <c>SensorActivation</c> → активация дерева →
  /// <c>OrientationReflex_1</c> → <c>GetAutomatizmByGeneticPurpose</c> → путь B-CAD →
  /// <see cref="MirrorAutomatizmService.TryCreateStage2CadEcho"/>.
  /// </para>
  /// <remarks>
  /// Автомatism-подсистемы и психика в базовую фикстуру не входят — поднимаются здесь
  /// идемпотентно (по образцу <see cref="CadStimulusActivationPathTests"/>), а зависимости
  /// пути B-CAD (InfluenceActionSystem, MirrorAutomatizmService, вербальный канал) подключаются
  /// так же, как в продакшн-сборке <c>IsidaEngine</c> (шаги 29/32/36).
  /// </remarks>
  [Collection("EngineIntegration")]
  public sealed class CadEchoLivePathRegressionTests : EngineIntegrationTestBase
  {
    public CadEchoLivePathRegressionTests(EngineFixture engine) : base(engine)
    {
      EnsureChainSystems();
      EnsurePurposeAndOrientationWiring();
      ReflexesActivator.Instance.SetPsychicSystemm(PsychicSystem.Instance);
      ResetStage2();
    }

    private static AutomatizmTreeSystem AutomatizmTree => AutomatizmTreeSystem.Instance;

    /// <summary>
    /// Идемпотентно поднимает Automatism-подсистемы и психику поверх фикстуры, переводит
    /// движок на стадию 2 и включает пульсацию с пульсом выше порога активации дерева
    /// (<see cref="PsychicSystem.MinGlobalPulseForAutomatizmTreeActivation"/>).
    /// </summary>
    private void EnsureChainSystems()
    {
      if (!ActionsImagesSystem.IsInitialized)
        ActionsImagesSystem.InitializeInstance(Engine.DataDir);
      if (!InfluenceActionsImagesSystem.IsInitialized)
        InfluenceActionsImagesSystem.InitializeInstance(Engine.DataDir);
      if (!AutomatizmTreeSystem.IsInitialized)
        AutomatizmTreeSystem.InitializeInstance(Engine.DataDir);
      if (!AutomatizmSystem.IsInitialized)
        AutomatizmSystem.InitializeInstance(Engine.DataDir);
      if (!EmotionsImageSystem.IsInitialized)
        EmotionsImageSystem.InitializeInstance(Engine.DataDir);
      if (!VerbalBrocaImagesSystem.IsInitialized)
        VerbalBrocaImagesSystem.InitializeInstance(Engine.DataDir);
      if (!CommandBrocaImagesSystem.IsInitialized)
        CommandBrocaImagesSystem.InitializeInstance(Engine.DataDir);
      if (!AutomatismResultTracker.IsInitialized)
        AutomatismResultTracker.InitializeInstance(AutomatizmSystem.Instance);

      if (!PsychicSystem.IsInitialized)
      {
        PsychicSystem.InitializeInstance(
            AutomatizmSystem.Instance,
            AutomatizmTreeSystem.Instance,
            InfluenceActionsImagesSystem.Instance,
            InfluenceActionSystem.Instance,
            ActionsImagesSystem.Instance,
            EmotionsImageSystem.Instance,
            SensorySystem.Instance,
            VerbalBrocaImagesSystem.Instance,
            CommandBrocaImagesSystem.Instance,
            AutomatismResultTracker.Instance,
            GomeostasSystem.Instance);
      }

      if (AutomatizmTree.Tree.Children.Count == 0)
        AutomatizmTree.CreateBasicAutomatizmTree();

      // ApplyMultipleInfluenceActions требует работающую пульсацию; активация дерева —
      // пульс ≥ MinGlobalPulseForAutomatizmTreeActivation. Ставим через backing fields.
      typeof(GlobalTimer)
          .GetField("<IsPulsationRunning>k__BackingField", BindingFlags.NonPublic | BindingFlags.Static)
          ?.SetValue(null, true);
      typeof(GlobalTimer)
          .GetField("<GlobalPulsCount>k__BackingField", BindingFlags.NonPublic | BindingFlags.Static)
          ?.SetValue(null, 10);
      typeof(PsychicSystem)
          .GetField("<PulseCount>k__BackingField", BindingFlags.NonPublic | BindingFlags.Instance)
          ?.SetValue(PsychicSystem.Instance, 10);

      // Обходим проверку TryEnsureAgentState (IsDead/IsFirstPulse — свойства) — как в
      // CadStimulusActivationPathTests.
      var gomeostasSystem = GomeostasSystem.Instance;
      var agentStateField = gomeostasSystem.GetType()
          .GetField("_agentState", BindingFlags.NonPublic | BindingFlags.Instance);
      var agentState = agentStateField?.GetValue(gomeostasSystem);
      agentState?.GetType().GetProperty("IsDead", BindingFlags.Public | BindingFlags.Instance)
          ?.SetValue(agentState, false);
      agentState?.GetType().GetProperty("IsFirstPulse", BindingFlags.Public | BindingFlags.Instance)
          ?.SetValue(agentState, false);

      // Связываем InfluenceActionSystem с PerceptionImagesSystem (фикстура не делает это автоматически).
      InfluenceActionSystem.Instance.SetPerceptionImagesSystem(PerceptionImagesSystem.Instance);
    }

    /// <summary>
    /// Подключает зависимости пути B-CAD так же, как продакшн-сборка IsidaEngine:
    /// PurposeGeneticImageSystem (шаг 29) с InfluenceActionSystem и Stage2-эхо-зависимостями,
    /// OrientationReflexSystem (шаг 32), AutomatismExecutionService (шаг 31) и
    /// <c>SetPsychicSystemDop</c> (шаг 35) — без них SensorActivation до пути B-CAD не доходит.
    /// </summary>
    private void EnsurePurposeAndOrientationWiring()
    {
      if (!PurposeGeneticImageSystem.IsInitialized)
      {
        PurposeGeneticImageSystem.InitializeInstance(
            InformationEnvironmentSystem.Instance,
            ActionsImagesSystem.Instance,
            AutomatizmSystem.Instance,
            AdaptiveActionsSystem.Instance);
      }
      PurposeGeneticImageSystem.Instance.SetInfluenceActionSystem(InfluenceActionSystem.Instance);
      // Зеркало — то же, что внутри PsychicSystem (как в IsidaEngine: context.MirrorAutomatizmService
      // = context.PsychicSystem.MirrorAutomatizmService).
      PurposeGeneticImageSystem.Instance.SetStage2EchoDependencies(
          PsychicSystem.Instance.MirrorAutomatizmService,
          VerbalBrocaImagesSystem.Instance,
          SensorySystem.Instance);

      if (!OrientationReflexSystem.IsInitialized)
      {
        OrientationReflexSystem.InitializeInstance(
            InformationEnvironmentSystem.Instance,
            PurposeGeneticImageSystem.Instance);
      }
      if (!OrientationReflexSystem.Instance.AreDependenciesSet)
        OrientationReflexSystem.Instance.SetDependencies(
            AutomatizmSystem.Instance,
            AutomatizmTreeSystem.Instance);

      if (!AutomatismExecutionService.IsInitialized)
        AutomatismExecutionService.InitializeInstance(
            AdaptiveActionsSystem.Instance,
            ActionsImagesSystem.Instance);

      PsychicSystem.Instance.SetPsychicSystemDop(
          AutomatismExecutionService.Instance,
          OrientationReflexSystem.Instance,
          PerceptionImagesSystem.Instance);
    }

    /// <summary>Готовит «чистый лист» 2 стадии: пустой реестр автоматизмов, сброшенные флаги стимула и фразовый гейт активатора.</summary>
    private void ResetStage2()
    {
      AppGlobalState.EvolutionStage = 2;
      AutomatizmSystem.Instance.DeleteAllAutomatizm();
      AutomatismResultTracker.Instance.ClearHistory();

      AppGlobalState.AutomatizmNodeId = 0;
      AppGlobalState.CurActiveVerbalId = 0;
      AppGlobalState.FlgConditionReflexes = false;
      AppGlobalState.UpdateGlobalConditionedReflexesActions(new List<int>());
      AppGlobalState.UpdateGlobalGeneticReflexesActions(new List<int>());
      InformationEnvironmentSystem.Instance.SetVeryActualSituation(false);
      GlobalTimer.Reset();

      // Активатор блокирует повторную фразовую активацию на том же пульсе
      // (_activatedFromPhrasePulse == pulseCount). Фикстура — общая на коллекцию, поэтому
      // сбрасываем счётчик, иначе тест, выполнившийся раньше, «съест» активацию следующего.
      typeof(ReflexesActivator)
          .GetField("_activatedFromPhrasePulse", BindingFlags.NonPublic | BindingFlags.Instance)
          ?.SetValue(ReflexesActivator.Instance, 0);
    }

    /// <summary>Создаёт образ CAD-рецепта (звено CadOps по контракту Params).</summary>
    private int CreateRecipe(string sessionId, int seqFrom, int seqTo)
    {
      var (id, _) = ActionsImagesSystem.Instance.CreateDeltaRecipeImage(
          sessionId, "cad.sketch.create cad.feature.extrude", "fp-" + seqTo, seqFrom, seqTo, checkUnicum: true);
      Assert.True(id > 0, "образ рецепта не создан");
      return id;
    }

    [Fact]
    public void VerbalStimulus_WithCadRecipe_Stage2_CreatesCadEchoThroughRealPath()
    {
      // Сценарий пользователя: стадия 2, деталь построена, вербальный стимул «пр» + CadOps-токены.
      // cadPhraseId в дереве отсутствует (CAD-узлы стадия 2 не создаёт) — до фикса защита D27
      // отменяла активацию целиком (узел=0), путь B-CAD не вызывался и создавался вербальный эхо.
      int phraseId = Engine.NextSeed();
      int unknownCadPhraseId = Engine.NextSeed();
      int recipeId = CreateRecipe("s2-live-" + Engine.NextSeed(), 1, 2);

      var (success, err) = InfluenceActionSystem.Instance.ApplyMultipleInfluenceActions(
          new List<int>(), new List<int> { phraseId }, new List<int>(),
          toneId: 0, moodId: 0,
          visualColorId: AgentVisualColor.White,
          cadPhraseId: unknownCadPhraseId,
          prevCadOpImageId: 0,
          cadStepRecipeImageId: recipeId);

      Assert.True(success, "стимул не применён: " + err);

      // Дерево активировано вербальными условиями (cadPhraseId в дерево не уходит — wildcard 9-го уровня).
      Assert.True(AppGlobalState.AutomatizmNodeId > 0,
          "вербальный стимул с CAD-рецептом не активировал дерево: путь B-CAD недостижим (регресс «курицы и яйца» D27)");
      var activated = AutomatizmTree.GetNodeById(AppGlobalState.AutomatizmNodeId);
      Assert.NotNull(activated);
      Assert.Equal(0, activated.CadPhraseId);

      // Путь B-CAD сработал: на активированном узле создан эхо-автоматизм с мотором-CAD-рецептом.
      var cadEcho = AutomatizmSystem.Instance.GetMotorsAutomatizmListFromTreeId(AppGlobalState.AutomatizmNodeId)
          .FirstOrDefault(a => a.ActionsImageID == recipeId);
      Assert.NotNull(cadEcho);
      Assert.Equal(AppGlobalState.AutomatizmNodeId, cadEcho.BranchID);
    }

    [Fact]
    public void VerbalStimulus_WithoutCadRecipe_Stage2_CreatesVerbalEcho()
    {
      // Контроль: фикс не должен ломать обычное вербальное обучение. Стимул без CAD-рецепта
      // (cadPhraseId=0, рецепт=0) — как повторная посылка «пр» с дедупом CadOps: создаётся
      // вербальный эхо-автоматизм (путь B), не CAD-эхо. Фраза регистрируется в вербальном
      // канале: путь B разбивает фразу на части (GetPartPhraseIdsFromPhraseId) и для
      // неизвестной фразы вернул бы null, не доходя до создания эхо.
      int phraseId = RegisterPhrase("пр");

      var (success, err) = InfluenceActionSystem.Instance.ApplyMultipleInfluenceActions(
          new List<int>(), new List<int> { phraseId }, new List<int>(),
          toneId: 0, moodId: 0,
          visualColorId: AgentVisualColor.White,
          cadPhraseId: 0,
          prevCadOpImageId: 0,
          cadStepRecipeImageId: 0);

      Assert.True(success, "стимул не применён: " + err);
      Assert.True(AppGlobalState.AutomatizmNodeId > 0, "вербальный стимул не активировал дерево");

      // Путь B сработал: на активированном узле появился эхо-автоматизм (мотор — образ-ответ
      // фразы, точный мотор не проверяем: он производен от образа стимула внутри сервиса).
      var motors = AutomatizmSystem.Instance.GetMotorsAutomatizmListFromTreeId(AppGlobalState.AutomatizmNodeId);
      Assert.NotNull(motors);
      Assert.NotEmpty(motors);
      Assert.All(motors, m => Assert.Equal(AppGlobalState.AutomatizmNodeId, m.BranchID));
    }

    /// <summary>Регистрирует слово/фразу в вербальном канале (авторитарный режим) и возвращает ID фразы.</summary>
    private int RegisterPhrase(string text)
    {
      var verbal = SensorySystem.Instance.VerbalChannel;
      bool originalMode = verbal.AuthoritativeMode;
      verbal.AuthoritativeMode = true;
      try
      {
        int? wordId = verbal.ProcessWord(text);
        Assert.True(wordId.HasValue, "слово не принято вербальным каналом: " + text);
        int? phraseId = verbal.ProcessPhrase(new List<int> { wordId.Value });
        Assert.True(phraseId.HasValue && phraseId.Value != 0, "фраза не собрана: " + text);
        return phraseId.Value;
      }
      finally
      {
        verbal.AuthoritativeMode = originalMode;
      }
    }
  }
}