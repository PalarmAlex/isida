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
  /// Интеграционный тест фазы D (PLAN-4 D27): CAD-стимул проходит продакшн-путь целиком —
  /// <c>InfluenceActionSystem.ApplyMultipleInfluenceActions(cadPhraseId)</c> →
  /// <c>PhraseStimulusActivated</c> → <c>ReflexesActivator.ActiveFromPhrase</c> →
  /// <c>PsychicSystem.SensorActivation(..., cadId)</c> → <c>AutomatizmTreeActivation</c>.
  /// До фазы D источник сигнала не был подключён: запись CAD-образа работала,
  /// а распознавание CAD-фразы не влияло на поведение (автоматизмы не активировались).
  /// </summary>
  /// <remarks>
  /// Automatism-подсистемы и психика в базовую фикстуру не входят — поднимаются здесь
  /// идемпотентно (по образцу <see cref="AutomatizmChainAssessmentTests"/>). Пульсация
  /// включается через backing fields, потому что у <c>GlobalTimer.IsPulsationRunning</c>/
  /// <c>GlobalPulsCount</c> и <c>PsychicSystem.PulseCount</c> сеттеры приватные.
  /// </remarks>
  [Collection("EngineIntegration")]
  public sealed class CadStimulusActivationPathTests : EngineIntegrationTestBase
  {
    public CadStimulusActivationPathTests(EngineFixture engine) : base(engine)
    {
      EnsureChainSystems();
      // Активатор получает психику через SetPsychicSystemm (в IsidaEngine это шаг 17).
      ReflexesActivator.Instance.SetPsychicSystemm(PsychicSystem.Instance);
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

      AppGlobalState.EvolutionStage = 2;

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

      // Активатор блокирует повторную фразовую активацию на том же пульсе
      // (_activatedFromPhrasePulse == pulseCount). Фикстура — общая на коллекцию, поэтому
      // сбрасываем счётчик, иначе тест, выполнившийся раньше, «съест» активацию следующего.
      typeof(ReflexesActivator)
          .GetField("_activatedFromPhrasePulse", BindingFlags.NonPublic | BindingFlags.Instance)
          ?.SetValue(ReflexesActivator.Instance, 0);

      // Обходим проверку TryEnsureAgentState (IsDead/IsFirstPulse — свойства) — как в
      // ApplyMultipleInfluenceActionsVisualColorTests.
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
    /// Условия, которые <c>SensorActivation</c> вычислит для чистого CAD-стимула: пустые списки
    /// фраз/команд/действий, тон=0, настроение=0, белый цвет. Возвращает значения, которые
    /// уйдут в дерево автоматизмов (baseId, emotionId, activityId, toneMoodId).
    /// </summary>
    private static (int BaseId, int EmotionId, int ActivityId, int ToneMoodId) CadStimulusConditions()
    {
      int baseId = (int)GomeostasSystem.Instance.GetHomeostasisState().OverallState;
      var styleIds = AppGlobalState.ActiveStyles.Select(s => s.Id).ToList();
      int emotionId = EmotionsImageSystem.Instance.CreateNewEmotionsImage(styleIds, true).Id;
      int activityId = 0; // CreateInfluenceActionsImage(пусто) → 0
      int toneMoodId = PsychicSystem.GetToneMoodID(0, 0);
      return (baseId, emotionId, activityId, toneMoodId);
    }

    [Fact]
    public void CadStimulus_ThroughRealPath_ActivatesCadBranch()
    {
      var (baseId, emotionId, activityId, toneMoodId) = CadStimulusConditions();
      int cadPhraseId = Engine.NextSeed();

      var (nodeId, _) = AutomatizmTree.CreateNewAutomatizmNode(
          AutomatizmTree.Tree, id: 0, baseId, emotionId, activityId, toneMoodId,
          simbolId: 0, verbID: 0, commandID: 0, visualID: 0,
          cadPhraseId, checkUnicum: true);
      Assert.True(nodeId > 0, "CAD-узел не создан");

      AppGlobalState.AutomatizmNodeId = 0;

      var (success, err) = InfluenceActionSystem.Instance.ApplyMultipleInfluenceActions(
          new List<int>(), new List<int>(), new List<int>(),
          toneId: 0, moodId: 0,
          visualColorId: AgentVisualColor.White,
          cadPhraseId: cadPhraseId);

      Assert.True(success, "CAD-стимул не применён: " + err);
      Assert.True(AppGlobalState.AutomatizmNodeId > 0,
          "CAD-стимул не активировал дерево: путь ApplyMultipleInfluenceActions → SensorActivation не замкнут");
      var activated = AutomatizmTree.GetNodeById(AppGlobalState.AutomatizmNodeId);
      Assert.NotNull(activated);
      Assert.Equal(cadPhraseId, activated.CadPhraseId);
    }

    [Fact]
    public void CadStimulus_WithoutCadPhrase_DoesNotActivateTree()
    {
      // Контроль: тот же путь, но cadPhraseId = 0 — чистый пустой стимул. SensorActivation
      // выходит по раннему гейту, дерево не активируется (иначе «отказ» в позитивном тесте
      // мог бы означать просто неработающую активацию вообще).
      AppGlobalState.AutomatizmNodeId = 0;

      var (success, err) = InfluenceActionSystem.Instance.ApplyMultipleInfluenceActions(
          new List<int>(), new List<int>(), new List<int>(),
          toneId: 0, moodId: 0,
          visualColorId: AgentVisualColor.White,
          cadPhraseId: 0);

      Assert.True(success, "пустой стимул не должен приводить к ошибке: " + err);
      Assert.Equal(0, AppGlobalState.AutomatizmNodeId);
    }

    [Fact]
    public void CadStimulus_UnknownCadPhrase_DoesNotActivateTree()
    {
      // Кросс-канальная защита (D27) в реальном пути: CAD-стимул, которого нет в дереве,
      // не активирует ни CAD-, ни вербальную ветку (HasCadPhraseInBranch → отказ).
      AppGlobalState.AutomatizmNodeId = 0;
      int unknownCadPhrase = Engine.NextSeed();

      var (success, err) = InfluenceActionSystem.Instance.ApplyMultipleInfluenceActions(
          new List<int>(), new List<int>(), new List<int>(),
          toneId: 0, moodId: 0,
          visualColorId: AgentVisualColor.White,
          cadPhraseId: unknownCadPhrase);

      Assert.True(success, "CAD-стимул не применён: " + err);
      Assert.Equal(0, AppGlobalState.AutomatizmNodeId);
    }
  }
}