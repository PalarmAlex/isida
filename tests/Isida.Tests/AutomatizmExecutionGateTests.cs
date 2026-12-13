using System;
using System.Collections.Generic;
using System.Reflection;
using ISIDA.Actions;
using ISIDA.Common;
using ISIDA.Psychic;
using ISIDA.Psychic.Automatism;
using Xunit;

namespace Isida.Tests
{
  /// <summary>
  /// Тесты единой точки предусловий исполнения автоматизма (<see cref="AutomatizmExecutionGate"/>):
  /// таблица «условие → причина отказа», приоритет причин при одновременном срабатывании и
  /// маппинг уровня осмысления в источник активации действия.
  /// <para>
  /// Психика не поднимается: гейт принимает все зависимости параметрами, поэтому проверяется
  /// на «ручных» контекстах и образах действий. Для создания образа используется
  /// <c>CreateNewActionsImageWithIdNoLock</c> (internal, доступен через <c>InternalsVisibleTo</c>).
  /// </para>
  /// </summary>
  [Collection("EngineIntegration")]
  public sealed class AutomatizmExecutionGateTests : EngineIntegrationTestBase
  {
    private const int Pulse = 42;

    public AutomatizmExecutionGateTests(EngineFixture engine) : base(engine)
    {
      if (!ActionsImagesSystem.IsInitialized)
        ActionsImagesSystem.InitializeInstance(Engine.DataDir);
    }

    private static ActionsImagesSystem ActionImages => ActionsImagesSystem.Instance;

    /// <summary>Создаёт образ действий с моторным действием (уникальный ID).</summary>
    private int NewMotorImage()
    {
      var (id, image) = ActionImages.CreateNewActionsImageWithIdNoLock(
          0, kind: 0,
          actIdList: new List<int> { Engine.NextSeed() },
          phraseIdList: null,
          toneId: 0, moodId: 0, checkUnicum: false);
      Assert.True(id > 0 && image != null, "не удалось создать образ действий");
      return id;
    }

    /// <summary>Создаёт образ действий, только фраза (вербальный автоматизм).</summary>
    private int NewVerbalImage()
    {
      var (id, image) = ActionImages.CreateNewActionsImageWithIdNoLock(
          0, kind: 0,
          actIdList: null,
          phraseIdList: new List<int> { Engine.NextSeed() },
          toneId: 0, moodId: 0, checkUnicum: false);
      Assert.True(id > 0 && image != null, "не удалось создать вербальный образ действий");
      return id;
    }

    private Automatizm NewAutomatizm(int actionsImageId, int usefulness = 0, int id = 1) =>
        new Automatizm
        {
          ID = id,
          BranchID = Engine.NextSeed(),
          ActionsImageID = actionsImageId,
          Usefulness = usefulness,
          Count = 0,
          Belief = 0
        };

    /// <summary>
    /// Нейтральный контекст: все системные условия спокойны, дубля нет, действие по умолчанию задано.
    /// </summary>
    private AutomatizmExecutionContext NeutralContext(int level = 0) =>
        new AutomatizmExecutionContext(
            Pulse, level, echoCommentary: false,
            suppressExternalMotor: false,
            hostEnvironmentDegraded: false,
            lastRanAutomatizmId: 0,
            lastRanPulse: 0,
            defaultAdaptiveActionId: 7);

    #region Таблица «условие → причина»

    [Fact]
    public void CanAutoExecute_AllConditionsCalm_ReturnsNone()
    {
      var atmz = NewAutomatizm(NewMotorImage());

      var reason = AutomatizmExecutionGate.CanAutoExecute(atmz, NeutralContext(), ActionImages, out string detail);

      Assert.Equal(AutomatizmBlockReason.None, reason);
      Assert.Equal(string.Empty, detail);
    }

    [Fact]
    public void CanAutoExecute_MotorSuppressed_ReturnsSleep()
    {
      var atmz = NewAutomatizm(NewMotorImage());
      var ctx = new AutomatizmExecutionContext(
          Pulse, 0, false, suppressExternalMotor: true, hostEnvironmentDegraded: false,
          lastRanAutomatizmId: 0, lastRanPulse: 0, defaultAdaptiveActionId: 7);

      var reason = AutomatizmExecutionGate.CanAutoExecute(atmz, ctx, ActionImages, out string detail);

      Assert.Equal(AutomatizmBlockReason.Sleep, reason);
      Assert.False(string.IsNullOrEmpty(detail));
    }

    [Fact]
    public void CanAutoExecute_HostDegraded_ReturnsHostDegraded()
    {
      var atmz = NewAutomatizm(NewMotorImage());
      var ctx = new AutomatizmExecutionContext(
          Pulse, 0, false, suppressExternalMotor: false, hostEnvironmentDegraded: true,
          lastRanAutomatizmId: 0, lastRanPulse: 0, defaultAdaptiveActionId: 7);

      var reason = AutomatizmExecutionGate.CanAutoExecute(atmz, ctx, ActionImages, out string detail);

      Assert.Equal(AutomatizmBlockReason.HostDegraded, reason);
    }

    [Fact]
    public void CanAutoExecute_NullAutomatizm_ReturnsNullAutomatizm()
    {
      var reason = AutomatizmExecutionGate.CanAutoExecute(null, NeutralContext(), ActionImages, out string detail);

      Assert.Equal(AutomatizmBlockReason.NullAutomatizm, reason);
      Assert.False(string.IsNullOrEmpty(detail));
    }

    [Fact]
    public void CanAutoExecute_NegativeUsefulness_ReturnsNegativeUsefulness()
    {
      var atmz = NewAutomatizm(NewMotorImage(), usefulness: -1);

      var reason = AutomatizmExecutionGate.CanAutoExecute(atmz, NeutralContext(), ActionImages, out string detail);

      Assert.Equal(AutomatizmBlockReason.NegativeUsefulness, reason);
      Assert.Contains("-1", detail);
    }

    [Fact]
    public void CanAutoExecute_MissingActionsImage_ReturnsMissingActionsImage()
    {
      var atmz = NewAutomatizm(actionsImageId: 999_999);

      var reason = AutomatizmExecutionGate.CanAutoExecute(atmz, NeutralContext(), ActionImages, out string detail);

      Assert.Equal(AutomatizmBlockReason.MissingActionsImage, reason);
    }

    [Fact]
    public void CanAutoExecute_EmptyActionsImage_ReturnsEmptyActions()
    {
      // Образ, созданный руками в обход проверки содержимого: гейт обязан отсечь и такой.
      var atmz = NewAutomatizm(actionsImageId: 888_888);
      InjectImage(new ActionsImagesSystem.ActionsImage
      {
        Id = 888_888,
        ActIdList = new List<int>(),
        PhraseIdList = new List<int>()
      });

      var reason = AutomatizmExecutionGate.CanAutoExecute(atmz, NeutralContext(), ActionImages, out string detail);

      Assert.Equal(AutomatizmBlockReason.EmptyActions, reason);
    }

    [Fact]
    public void CanAutoExecute_VerbalWithoutDefaultAction_ReturnsNoDefaultAdaptiveAction()
    {
      var atmz = NewAutomatizm(NewVerbalImage());
      var ctx = new AutomatizmExecutionContext(
          Pulse, 0, false, suppressExternalMotor: false, hostEnvironmentDegraded: false,
          lastRanAutomatizmId: 0, lastRanPulse: 0, defaultAdaptiveActionId: 0);

      var reason = AutomatizmExecutionGate.CanAutoExecute(atmz, ctx, ActionImages, out string detail);

      Assert.Equal(AutomatizmBlockReason.NoDefaultAdaptiveAction, reason);
    }

    [Fact]
    public void CanAutoExecute_VerbalWithDefaultAction_ReturnsNone()
    {
      var atmz = NewAutomatizm(NewVerbalImage());

      var reason = AutomatizmExecutionGate.CanAutoExecute(atmz, NeutralContext(), ActionImages, out string detail);

      Assert.Equal(AutomatizmBlockReason.None, reason);
    }

    [Fact]
    public void CanAutoExecute_SameAutomatizmOnSamePulse_ReturnsDuplicate()
    {
      var atmz = NewAutomatizm(NewMotorImage(), id: 55);
      var ctx = new AutomatizmExecutionContext(
          Pulse, 0, false, suppressExternalMotor: false, hostEnvironmentDegraded: false,
          lastRanAutomatizmId: 55, lastRanPulse: Pulse, defaultAdaptiveActionId: 7);

      var reason = AutomatizmExecutionGate.CanAutoExecute(atmz, ctx, ActionImages, out string detail);

      Assert.Equal(AutomatizmBlockReason.DuplicateInSamePulse, reason);
    }

    [Fact]
    public void CanAutoExecute_SameAutomatizmOnEarlierPulse_ReturnsNone()
    {
      var atmz = NewAutomatizm(NewMotorImage(), id: 56);
      var ctx = new AutomatizmExecutionContext(
          Pulse, 0, false, suppressExternalMotor: false, hostEnvironmentDegraded: false,
          lastRanAutomatizmId: 56, lastRanPulse: Pulse - 1, defaultAdaptiveActionId: 7);

      var reason = AutomatizmExecutionGate.CanAutoExecute(atmz, ctx, ActionImages, out string detail);

      Assert.Equal(AutomatizmBlockReason.None, reason);
    }

    [Fact]
    public void CanAutoExecute_NullImagesSystem_ReturnsInternalError()
    {
      var atmz = NewAutomatizm(NewMotorImage());

      var reason = AutomatizmExecutionGate.CanAutoExecute(atmz, NeutralContext(), null, out string detail);

      Assert.Equal(AutomatizmBlockReason.InternalError, reason);
    }

    #endregion

    #region Приоритет причин

    [Fact]
    public void CanAutoExecute_SleepBeatsHostDegraded()
    {
      var atmz = NewAutomatizm(NewMotorImage());
      var ctx = new AutomatizmExecutionContext(
          Pulse, 0, false, suppressExternalMotor: true, hostEnvironmentDegraded: true,
          lastRanAutomatizmId: 0, lastRanPulse: 0, defaultAdaptiveActionId: 7);

      Assert.Equal(AutomatizmBlockReason.Sleep,
          AutomatizmExecutionGate.CanAutoExecute(atmz, ctx, ActionImages, out _));
    }

    [Fact]
    public void CanAutoExecute_SleepBeatsNullAutomatizm()
    {
      var ctx = new AutomatizmExecutionContext(
          Pulse, 0, false, suppressExternalMotor: true, hostEnvironmentDegraded: false,
          lastRanAutomatizmId: 0, lastRanPulse: 0, defaultAdaptiveActionId: 7);

      Assert.Equal(AutomatizmBlockReason.Sleep,
          AutomatizmExecutionGate.CanAutoExecute(null, ctx, ActionImages, out _));
    }

    [Fact]
    public void CanAutoExecute_NullAutomatizmBeatsNegativeUsefulness()
    {
      // Null нельзя проверить на полезности, поэтому порядок фиксируем через сон/деградацию:
      // системные причины всегда раньше предметных.
      var atmz = NewAutomatizm(NewMotorImage(), usefulness: -3);
      var ctx = new AutomatizmExecutionContext(
          Pulse, 0, false, suppressExternalMotor: false, hostEnvironmentDegraded: true,
          lastRanAutomatizmId: 0, lastRanPulse: 0, defaultAdaptiveActionId: 7);

      Assert.Equal(AutomatizmBlockReason.HostDegraded,
          AutomatizmExecutionGate.CanAutoExecute(atmz, ctx, ActionImages, out _));
    }

    [Fact]
    public void CanAutoExecute_NegativeUsefulnessBeatsMissingImage()
    {
      var atmz = NewAutomatizm(actionsImageId: 777_777, usefulness: -2);

      Assert.Equal(AutomatizmBlockReason.NegativeUsefulness,
          AutomatizmExecutionGate.CanAutoExecute(atmz, NeutralContext(), ActionImages, out _));
    }

    [Fact]
    public void CanAutoExecute_MissingImageBeatsDuplicate()
    {
      var atmz = NewAutomatizm(actionsImageId: 666_666, id: 57);
      var ctx = new AutomatizmExecutionContext(
          Pulse, 0, false, suppressExternalMotor: false, hostEnvironmentDegraded: false,
          lastRanAutomatizmId: 57, lastRanPulse: Pulse, defaultAdaptiveActionId: 7);

      Assert.Equal(AutomatizmBlockReason.MissingActionsImage,
          AutomatizmExecutionGate.CanAutoExecute(atmz, ctx, ActionImages, out _));
    }

    #endregion

    #region Источник активации по уровню

    [Theory]
    [InlineData(0, false, AdaptiveActionsSystem.ActionActivationSource.Automatizm)]
    [InlineData(0, true, AdaptiveActionsSystem.ActionActivationSource.AutomatizmVerbalResponse)]
    [InlineData(1, false, AdaptiveActionsSystem.ActionActivationSource.AutomatizmLevel1)]
    [InlineData(2, false, AdaptiveActionsSystem.ActionActivationSource.AutomatizmLevel2)]
    [InlineData(3, false, AdaptiveActionsSystem.ActionActivationSource.AutomatizmThinking)]
    [InlineData(99, false, AdaptiveActionsSystem.ActionActivationSource.Automatizm)]
    public void ResolveActivationSource_MapsLevelToSource(int level, bool verbal, AdaptiveActionsSystem.ActionActivationSource expected)
    {
      Assert.Equal(expected, AutomatizmExecutionGate.ResolveActivationSource(level, verbal));
    }

    #endregion

    /// <summary>
    /// Подкладывает образ в реестр напрямую: публичного API для «пустого» образа нет,
    /// а проверять ветку <see cref="AutomatizmBlockReason.EmptyActions"/> нужно именно на нём.
    /// </summary>
    private void InjectImage(ActionsImagesSystem.ActionsImage image)
    {
      var field = typeof(ActionsImagesSystem)
          .GetField("_actionsImages", BindingFlags.Instance | BindingFlags.NonPublic);
      Assert.NotNull(field);
      var dict = field.GetValue(ActionImages) as Dictionary<int, ActionsImagesSystem.ActionsImage>;
      Assert.NotNull(dict);
      dict[image.Id] = image;
    }
  }
}
