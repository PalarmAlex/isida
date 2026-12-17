using System;
using System.Collections.Generic;
using System.Linq;
using ISIDA.Actions;
using ISIDA.Common;
using ISIDA.Gomeostas;
using ISIDA.Psychic;
using ISIDA.Psychic.Automatism;
using ISIDA.Sensors;
using Xunit;

namespace Isida.Tests
{
  /// <summary>
  /// Мост «вердикт мотора → оценка звена цепочки» (ТЗ CadOps R10/R12).
  /// <para>
  /// Хост исполняет звено (CAD-реплей поверх шаблона) и в момент завершения сравнивает отпечаток
  /// геометрии с эталоном лога. Вердикт уходит в
  /// <see cref="AutomatismResultTracker.NotifyMotorCompletedWithAssessment"/> и ДОЛЖЕН быть записан
  /// до истечения окна ожидания: иначе <see cref="AutomatismExecutionService.ProcessAutomatizmChainsPulse"/>
  /// по таймауту применит стадийный дефолт (на стадии 2 — 0), и полезность звена не сдвинется вовсе.
  /// </para>
  /// <para>
  /// Цепочки автоматизмов (<see cref="AutomatizmChainsSystem"/>, <see cref="PsychicSystem"/>,
  /// <see cref="AutomatismExecutionService"/>) в базовую <see cref="EngineFixture"/> не входят,
  /// поэтому поднимаются здесь идемпотентно поверх того же временного каталога. Пульсы подаются
  /// аргументом в <c>ProcessAutomatizmChainsPulse</c> — глобальный счётчик таймера не двигается.
  /// </para>
  /// </summary>
  [Collection("EngineIntegration")]
  public sealed class AutomatizmChainAssessmentTests : EngineIntegrationTestBase
  {
    /// <summary>Пульс запуска цепочки: произвольная база, дальше считаем от него.</summary>
    private const int StartPulse = 100;

    public AutomatizmChainAssessmentTests(EngineFixture engine) : base(engine)
    {
      EnsureChainSystems();
    }

    private static AutomatizmSystem Autom => AutomatizmSystem.Instance;
    private static AutomatizmChainsSystem Chains => AutomatizmChainsSystem.Instance;
    private static AutomatismExecutionService Execution => AutomatismExecutionService.Instance;

    /// <summary>
    /// Идемпотентно поднимает цепочки автоматизмов и сервис исполнения поверх фикстуры и связывает
    /// трекер результатов с сервисом исполнения (в продакшн это делает <c>IsidaEngine</c>).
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

      if (!AutomatizmChainsSystem.IsInitialized)
        AutomatizmChainsSystem.InitializeInstance(AutomatizmSystem.Instance);

      if (!AutomatismExecutionService.IsInitialized)
      {
        AutomatismExecutionService.InitializeInstance(
            AdaptiveActionsSystem.Instance,
            ActionsImagesSystem.Instance);
      }

      AutomatismExecutionService.InitializeWithDependencies(
          AutomatizmSystem.Instance,
          PsychicSystem.Instance,
          AutomatizmChainsSystem.Instance);

      AutomatismResultTracker.Instance.SetAutomatismExecutionService(AutomatismExecutionService.Instance);

      if (AutomatizmTreeSystem.Instance.Tree.Children.Count == 0)
        AutomatizmTreeSystem.Instance.CreateBasicAutomatizmTree();
    }

    /// <summary>
    /// Собирает цепочку из одного звена, привязанную к новому автоматизму, и активирует её.
    /// Возвращает <c>(chainId, linkId, automatizmId)</c>.
    /// </summary>
    private (int ChainId, int LinkId, int AutomatizmId) StartSingleLinkChain()
    {
      AppGlobalState.EvolutionStage = 2;

      int actionsImageId = ActionsImagesSystem.Instance.CreateNewActionsImage(
              1,
              new List<int> { Engine.SeedAdaptiveActionId },
              new List<int>(),
              0,
              0,
              checkUnicum: false)
          .Id;

      var (automatizmId, automatizm) = Autom.CreateNewAutomatizm(
          Engine.NextSeed(),
          actionsImageId,
          checkUnicum: false);
      Assert.True(automatizmId > 0, "не удалось создать автоматизм");

      var link = new AutomatizmChainsSystem.ChainLink
      {
        ID = 1,
        ActionsImageId = actionsImageId,
        SuccessNextLink = 0,
        FailureNextLink = 0,
        Description = "CAD-реплей звена"
      };

      var (chainId, warnings) = Chains.AddAutomatizmChain(
          "CadOps тестовая цепочка",
          "Одно звено для проверки вердикта мотора",
          new List<AutomatizmChainsSystem.ChainLink> { link },
          treeNodeId: 0,
          startAutomatizmId: automatizmId);
      Assert.True(chainId > 0, "AddAutomatizmChain вернул 0: " + string.Join("; ", warnings ?? new string[0]));

      Assert.True(Autom.AttachChainToAutomatizm(automatizmId, chainId), "цепочка не привязана к автоматизму");

      var (activated, activatedChainId) = Execution.TryActivateChainForAutomatizm(automatizmId, StartPulse);
      Assert.True(activated, "цепочка не активировалась (chainId=" + activatedChainId + ")");
      Assert.Equal(chainId, activatedChainId);

      // Звено должно дождаться оценки: мотор «выполняется», окно ожидания открыто.
      Assert.True(
          Execution.IsChainWaitingForResult(chainId),
          "звено не перешло в ожидание результата — ExecuteChainLink не выполнил действие");

      return (chainId, 1, automatizmId);
    }

    private static int LinkUsefulness(int chainId, int linkId) =>
        Chains.GetChain(chainId).Links.First(l => l.ID == linkId).ChainUsefulness;

    /// <summary>
    /// Гейт фазы D: вердикт, записанный ДО таймаута, двигает полезность звена — вместо
    /// стадийного дефолта (на стадии 2 это 0) применяется оценка вердикта (<c>−1</c> = расхождение отпечатка).
    /// </summary>
    [Fact]
    public void VerdictBeforeTimeout_MovesLinkUsefulness()
    {
      var (chainId, linkId, automatizmId) = StartSingleLinkChain();
      Assert.Equal(0, LinkUsefulness(chainId, linkId));

      Assert.True(
          AutomatismResultTracker.Instance.NotifyMotorCompletedWithAssessment(automatizmId, -1),
          "вердикт не записан в активное звено");

      // Окно ожидания: ReflexActionDisplayDuration пульсов. На первом пульсе за окном таймаут
      // закрывает звено и применяет уже записанную оценку.
      Execution.ProcessAutomatizmChainsPulse(StartPulse + 5);

      Assert.Equal(-1, LinkUsefulness(chainId, linkId));
    }

    /// <summary>
    /// Контроль прежнего поведения: без вердикта по таймауту применяется стадийный дефолт,
    /// на стадии 2 — 0, полезность звена не меняется.
    /// </summary>
    [Fact]
    public void WithoutVerdict_TimeoutAppliesStageDefault()
    {
      var (chainId, linkId, _) = StartSingleLinkChain();

      Execution.ProcessAutomatizmChainsPulse(StartPulse + 5);

      Assert.Equal(0, LinkUsefulness(chainId, linkId));
    }

    /// <summary>
    /// Вердикт на чужой автоматизм отклоняется: активная цепочка не должна получать оценку
    /// от реплея другой сессии (гонка «разбор N vs сессия N+1», ТЗ R15).
    /// </summary>
    [Fact]
    public void VerdictForOtherAutomatizm_IsRejected()
    {
      var (chainId, linkId, automatizmId) = StartSingleLinkChain();

      Assert.False(
          AutomatismResultTracker.Instance.NotifyMotorCompletedWithAssessment(automatizmId + 1000, 1),
          "вердикт на чужой автоматизм не должен применяться");

      Execution.ProcessAutomatizmChainsPulse(StartPulse + 5);

      Assert.Equal(0, LinkUsefulness(chainId, linkId));
    }
  }
}