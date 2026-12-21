using System.Collections.Generic;
using ISIDA.Actions;
using ISIDA.Common;
using ISIDA.Gomeostas;
using ISIDA.Psychic;
using ISIDA.Psychic.Automatism;
using ISIDA.Reflexes;
using Xunit;

namespace Isida.Tests
{
  /// <summary>
  /// Регрессионные тесты: автоматизм, ссылающийся на отсутствующий образ действий
  /// (automatizm.dat и action_images.dat разошлись, например после сброса стадий/данных),
  /// не должен ронять проверку в <see cref="PurposeGeneticImageSystem.GetBasicAutomatizmByPurpose"/>
  /// (раньше — NullReferenceException на <c>actImg.ToneId</c>).
  /// </summary>
  [Collection("EngineIntegration")]
  public sealed class BasicAutomatizmMissingActionsImageRegressionTests : EngineIntegrationTestBase
  {
    /// <summary>ID образа действий, которого заведомо нет в системе.</summary>
    private const int MissingActionsImageId = 999999;

    private readonly int _actionId;

    /// <summary>Поднимает подсистемы автоматизмов и цель, готовит действие для G_AD.</summary>
    public BasicAutomatizmMissingActionsImageRegressionTests(EngineFixture engine) : base(engine)
    {
      EnsureAutomatismSystems();
      EnsurePurposeSystem();

      int stage = AppGlobalState.EvolutionStage;
      AppGlobalState.EvolutionStage = 0;
      try
      {
        var (paramId, _) = GomeostasSystem.Instance.AddParameter(
            "Тест-параметр-без-образа-" + Engine.NextSeed(), "", 50f, 50, 50, 1);
        var (actionId, _) = AdaptiveActionsSystem.Instance.AddAction(
            "Тест-G_AD-без-образа-" + Engine.NextSeed(), "", targetGomeoParamIdArr: new List<int> { paramId }, Vigor: 5);
        _actionId = actionId;
      }
      finally
      {
        AppGlobalState.EvolutionStage = stage;
      }
    }

    private static AutomatizmSystem Autom => AutomatizmSystem.Instance;

    private void EnsureAutomatismSystems()
    {
      if (!ActionsImagesSystem.IsInitialized)
        ActionsImagesSystem.InitializeInstance(Engine.DataDir);
      if (!InfluenceActionsImagesSystem.IsInitialized)
        InfluenceActionsImagesSystem.InitializeInstance(Engine.DataDir);
      if (!AutomatizmTreeSystem.IsInitialized)
        AutomatizmTreeSystem.InitializeInstance(Engine.DataDir);
      if (!AutomatizmSystem.IsInitialized)
        AutomatizmSystem.InitializeInstance(Engine.DataDir);
      if (!AutomatismResultTracker.IsInitialized)
        AutomatismResultTracker.InitializeInstance(AutomatizmSystem.Instance);

      if (AutomatizmTreeSystem.Instance.Tree.Children.Count == 0)
        AutomatizmTreeSystem.Instance.CreateBasicAutomatizmTree();
    }

    private void EnsurePurposeSystem()
    {
      if (!PurposeGeneticImageSystem.IsInitialized)
      {
        PurposeGeneticImageSystem.InitializeInstance(
            InformationEnvironmentSystem.Instance,
            ActionsImagesSystem.Instance,
            AutomatizmSystem.Instance,
            AdaptiveActionsSystem.Instance);
      }
      PurposeGeneticImageSystem.Instance.SetGeneticReflexesSystem(GeneticReflexesSystem.Instance);
    }

    [Fact]
    public void GetBasicAutomatizmByPurpose_MissingActionsImage_ReturnsNullWithoutThrowing()
    {
      AppGlobalState.EvolutionStage = 3;
      AppGlobalState.DefaultAdaptiveActionId = _actionId;
      AppGlobalState.DominantParam = 0;
      AppGlobalState.UpdateGlobalConditionedReflexesActions(new List<int>());
      AppGlobalState.UpdateGlobalGeneticReflexesActions(new List<int>());
      InformationEnvironmentSystem.Instance.SetVeryActualSituation(false);

      // Автоматизм создаётся с ID образа, которого нет в ActionsImagesSystem — как после
      // расхождения файлов automatizm.dat и action_images.dat.
      Assert.Null(ActionsImagesSystem.Instance.GetActionsImage(MissingActionsImageId));
      var (id, atmz) = AutomatizmSystem.Instance.CreateNewAutomatizm(0, MissingActionsImageId, checkUnicum: false);
      Assert.NotNull(atmz);
      Assert.True(id > 0);

      var result = PurposeGeneticImageSystem.Instance.GetBasicAutomatizmByPurpose(id);

      Assert.Null(result);
    }
  }
}
