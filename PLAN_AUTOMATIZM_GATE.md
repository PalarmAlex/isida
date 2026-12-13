# План: арбитраж исполнения автоматизмов и стадийная инерция

Источник задачи — сверка с Go-прототипом `D:\Программы\BOT` (движок психики) и `D:\Программы\go` (PHP-интерфейс).

**Принципиальное ограничение:** логика блокировок и порогов **сводится из текущего кода isida**, а не копируется из Go. Go используется только как контрольный список для сверки **после** сведения. Ни одна константа, ни одно условие не переносится «как в оригинале» без проверки, что оно соответствует фактическому поведению isida.

Объём работ ограничен тремя пунктами:

1. Арбитраж уровня 1 (`ProcessLevel1`) — сомнение/прогноз вместо безусловного пропуска.
2. `CanAutoExecute` — единая точка предусловий исполнения + причина отказа + метка уровня в выдаче.
3. Стадийная инерция надёжности (`GetReliabilityStep` / `TryPassivate`) вместо линейного `Usefulness ±1`.

Пункты связаны: (2) создаёт точку, через которую проходит (1); (3) меняет исход, который (1) и (2) наблюдают. Порядок выполнения обязателен — 2 → 1 → 3, иначе придётся дважды переписывать вызывающие сайты.

---

## Пункт 2. `CanAutoExecute` — единая точка предусловий (делать первым)

### 2.1. Инвентаризация (только чтение, без правок)

Выписать все фактические предусловия исполнения автоматизма, зафиксировав файл:строку.

Подтверждённые на момент составления плана:

| Проверка | Место | Дубль? |
|---|---|---|
| сон, подавление моторики | `Psychic\PsychicSystem.cs:1630`, `:479`, `:526` | 3 места, 1 условие |
| деградация среды хоста | `Psychic\PsychicSystem.cs:1638`, `Psychic\Automatism\AutomatismExecutionService.cs:220`, `:334` | **да, дубль** |
| `Usefulness < 0` | `Psychic\PsychicSystem.cs:1647`, `AutomatismExecutionService.cs:231` | **да, дубль** |
| `automatizm == null` | `PsychicSystem.cs:1627`, `AutomatismExecutionService.cs:227` | да |
| `ActionsImage == null` | `AutomatismExecutionService.cs:235` | нет |
| нет действий и нет фразы | `AutomatismExecutionService.cs:243-252` | нет |
| `DefaultAdaptiveActionId <= 0` | `AutomatismExecutionService.cs:249` | нет |
| «уже идёт ожидание оценки оператора» | **не в точке запуска**; на вызывающих сайтах (`PsychicSystem.cs:891-900`) | отсутствует как инвариант |
| «повторный запуск на том же пульсе» | нет | отсутствует |
| режим наблюдения / обучения | не влияет на исполнение | — |
| `echoCommentary` (стадия 3) | `PsychicSystem.cs:936`, `AutomatismExecutionService.cs:258` | не блокировка, но меняет источник |

Дополнительно зафиксировать **косвенные** подавления: `_pendingChainActivation`, `IsAutomatizmChainActive`, `_currentAutomatizmId`, `WasRunPurposeActionFunc` (если есть аналог), `MentalReasonBlocing` (если портирован).

Результат шага — таблица в этом файле (раздел «Приложение А»), без изменений кода.

### 2.2. Новый тип причины отказа

Файл: `Psychic\Automatism\AutomatizmExecutionGate.cs` (новый).

```csharp
public enum AutomatizmBlockReason
{
  None = 0,
  Sleep,                    // подавление моторики во сне
  HostDegraded,             // внешняя среда в деградации
  NullAutomatizm,
  NegativeUsefulness,       // Usefulness < 0
  MissingActionsImage,
  EmptyActions,             // нет ни действий, ни фразы
  NoDefaultAdaptiveAction,
  WaitingForOperatorEval,   // уже открыто окно ожидания
  AlreadyRanThisPulse,      // повторный запуск на том же пульсе
  ChainActive,              // активна цепочка
  InternalError
}
```

Правила:
- значение `None` — единственное разрешающее;
- каждый член получает XML-комментарий (`CS1591` в проекте — ошибка);
- причина попадает в `ShortLogChannel` и в существующий `ResearchLogger` без изменения формата CSV (добавляется колонка только если она уже есть; иначе — в текстовое поле).

### 2.3. Сам гейт

Файл: `Psychic\Automatism\AutomatizmExecutionGate.cs`.

```csharp
public readonly struct AutomatizmExecutionContext
{
  public int Pulse { get; }
  public int Level { get; }          // 0 штатный, 1 L1, 2 L2, 3 мышление
  public bool EchoCommentary { get; }
  public bool OperatorEvaluationOpen { get; }
  public int LastRanPulse { get; }
}

public static class AutomatizmExecutionGate
{
  public static AutomatizmBlockReason CanAutoExecute(
      Automatizm automatizm,
      AutomatizmExecutionContext context,
      out string detail);
}
```

Требования:
- **никаких обращений к `Instance`** внутри гейта — все зависимости передаются параметрами или читаются из `AppGlobalState` (он статический и уже используется в этих местах);
- порядок проверок фиксирован и документирован (сначала дешёвые и «системные», затем предметные);
- `detail` — короткая человекочитаемая строка для лога, без интерполяции тяжёлых объектов.

### 2.4. Встраивание

1. `PsychicSystem.ExecuteAutomatizm(Automatizm, bool)` (`:1625`) — оставить как единственный вход, но тело свести к:
   ```
   var reason = AutomatizmExecutionGate.CanAutoExecute(...);
   if (reason != None) { log; return false; }
   → _automatismExecutionService.ExecuteAutomatizmWithChains(...)
   ```
2. Удалить дублирующие проверки в `AutomatismExecutionService.ExecuteAutomatizm` (`:220`, `:231`) и `ExecuteAdaptiveActions` (`:334`), заменив их комментарием «предусловия см. AutomatizmExecutionGate». **Важно:** `HostEnvironmentDegraded` в `ExecuteAdaptiveActions` проверяется для рефлексов тоже — если метод вызывается не только из автоматизмов, проверку оставить и пометить как «второй рубеж для неавтоматических вызовов».
3. Убрать проверки `SuppressExternalMotor` с вызывающих сайтов `:479`, `:526` — они остаются в гейте.
4. Добавить в `isida.csproj` строку `<Compile Include="Psychic\Automatism\AutomatizmExecutionGate.cs" />` рядом с `AutomatismExecutionService.cs` (проект не SDK-style).

### 2.5. Метка уровня в выдаче

Уровень уже вычисляется, но живёт только в логе (`AppGlobalState.UpdateThinkingLevelInfo`, `:502`).

- Расширить `ActionActivationSource` (`Actions\AdaptiveActionsSystem.cs:241`) новыми членами: `AutomatizmLevel1`, `AutomatizmLevel2`, `AutomatizmThinking`. Старые `Automatizm` / `AutomatizmVerbalResponse` сохранить для обратной совместимости хостов.
- `AutomatizmExecutionContext.Level` передавать в `ExecuteAdaptiveActions` вместо булева `echoCommentary`-разветвления.
- **Не менять** существующие числовые значения enum (хосты могут их сериализовать) — только добавить новые.

### 2.6. Тесты (пункт 2)

`tests\Isida.Tests\AutomatizmExecutionGateTests.cs`:
- таблица «условие → ожидаемая причина» по каждому члену `AutomatizmBlockReason`;
- приоритет причин при одновременном срабатывании двух условий;
- «нет дублей»: при `HostEnvironmentDegraded = true` причина возвращается один раз и именно из гейта (проверка по логу-мок);
- регресс: исполнение при всех `None` по-прежнему доходит до `ExecuteAdaptiveActions`.

---

## Пункт 1. Арбитраж уровня 1 в `ProcessLevel1`

### 1.1. Что есть сейчас

`Psychic\PsychicSystem.cs:1264-1298`:

```
staff = GetAutomatizmFromNode(nodeId, 0)
if staff == null                 → (false, null)
if staff.Usefulness < 0          → NeedThinkingAboutAutomatizm = true; (false, null)
if env == null                   → (true, staff)
if env.Danger                    → (true, staff)
if env.VeryActualSituation:
    прогноз по эпизодике; если acc > 0 && eff < 0 → (false, null)
return (true, staff)
```

Проблема: в спокойной ситуации (`!Danger && !VeryActualSituation`) прогноз **не считается вообще** — автоматизм исполняется без проверки. Именно этот режим доминирует в обычном диалоге.

### 1.2. Целевое поведение

Три ветки вместо двух:

| Условие | Действие |
|---|---|
| `env.Danger` | исполнить штатный без проверки (как сейчас) |
| `!env.Danger` | сомнение: прогноз по эпизодике **всегда**, когда есть `stimulusActionsImageId > 0` и `staff.ActionsImageID > 0` |
| прогноз `acc > 0 && eff < 0` | не исполнять: понизить надёжность (через п.3), `NeedThinkingAboutAutomatizm = true`, вернуть `(false, null)` |
| прогноз уверенно положительный (`acc > 0 && eff >= 0`) | исполнить, пометить уровень 1 |
| прогноза нет (`acc == 0`) | исполнить, но пометить `needThinkingAboutAutomatizm = true` (наблюдение, без блокировки) |

`VeryActualSituation` перестаёт быть отдельным условием расчёта прогноза — остаётся только усилителем веса при понижении надёжности.

### 1.3. Реализация

1. Вынести расчёт прогноза в отдельный приватный метод `TryGetStaffPrognosis(...)` рядом с `ProcessLevel1`, чтобы его можно было тестировать без сборки всего `PsychicSystem`.
2. Заменить блок `if (env.VeryActualSituation && !env.Danger)` на безусловный вызов при `!env.Danger`.
3. При негативном прогнозе **не** вызывать понижение напрямую — вызывать `TryPassivate` из пункта 3 (сначала заглушка `Usefulness -= 1`, затем заменяется).
4. Логирование: сохранить текущие `Logger.Info` + добавить `ShortLogChannel.WriteBlock("МЫШЛЕНИЕ L1 (прогноз):", ...)` с `acc`, `eff`, решением. Формат согласовать с существующим `МЫШЛЕНИЕ L2 (опыт)`.
5. Учесть `IsUnrecognizedPhraseFromAtmtzmTreeActivation`-аналог: если в isida есть флаг нераспознанной фразы, при нём прогноз по эпизодике ненадёжен — трактовать как `acc == 0`.

### 1.4. Риски

- **Рост числа переходов на уровень 2.** Ожидаемо и желательно, но может увеличить нагрузку. Мера: считать прогноз только при наличии прямых правил (тот же путь, что `GetAutomatizmActionPrognosis`), не расширять поиск.
- **Изменение поведения сценариев.** Часть `Scenarios\` может опираться на безусловное исполнение. Перед правкой — прогнать сценарные тесты и зафиксировать текущие результаты как базовые.
- **Стадия 3.** Проверить, что новая ветка не срабатывает на стадии 3 (там другой контур — зеркало/попугай). `ProcessLevel1` вызывается только из `TryProcessThinkingLevels`, который на стадии 3 не используется, но проверить по вызовам.

### 1.5. Тесты (пункт 1)

`tests\Isida.Tests\ProcessLevel1ArbitrationTests.cs`:
- спокойная ситуация + негативный прогноз → `(false, null)`, `NeedThinkingAboutAutomatizm = true`;
- спокойная ситуация + положительный прогноз → `(true, staff)`, уровень 1;
- спокойная ситуация + нет правил → `(true, staff)`, но `NeedThinkingAboutAutomatizm = true`;
- `Danger = true` → исполнение без расчёта прогноза (проверить, что прогноз не вызывался);
- `Usefulness < 0` → прежнее поведение не изменилось;
- `VeryActualSituation` без `Danger` → тот же результат, что и в спокойной ситуации при равном прогнозе (условие больше не влияет на факт расчёта).

---

## Пункт 3. Стадийная инерция надёжности

### 3.1. Что есть сейчас

- `AutomatizmConsolidationService.GetInitialUsefulness` (`:26`): стадия 2 → 2, стадия 3 → 1, иначе 0. `Echo` → 0.
- `AutomatismResultTracker.UpdateAutomatizmUsefulness` (`:1161`): `Usefulness += assessment`, clamp ±10. **Без шага, без порога, без `Count`.**
- `AutomatizmSystem.AfterAutomatizmUsefulnessUpdated` (`:462`) → `ReconcileStaffAfterNegativeUsefulnessNoLock` (`:518`): при `Usefulness < 0` штатность снимается немедленно.

Следствие: автоматизм с `Usefulness = 0` после **одного** негативного отклика уходит в −1 и теряет штатность. Порог отсутствует.

### 3.2. Целевая механика

Ввести два понятия, **явно выведенные из текущего поведения isida**, а не из Go:

- **Шаг надёжности** `GetReliabilityStep(stage)` — насколько сильно один отклик двигает уверенность. Чем младше стадия, тем крупнее шаг (реакция закрепляется/отбрасывается быстрее).
- **Порог пассивации** `TryPassivate(automatizm, effect)` — правило, при котором `Usefulness` уходит в отрицательные. Не «любой негатив», а накопленный.

Черновая форма (числа подлежат калибровке по сценарным тестам, **не копировать из Go**):

```
step = stage == 2 ? 5 : stage == 3 ? 2 : 1

TryPassivate(atmz, effect):
  atmz.Count -= step
  if effect < -5
     || (atmz.Usefulness == 0 && atmz.Count == 0)
     || (stage == 2 && atmz.Count < 0):
       atmz.Count = 1; atmz.Usefulness = -1
  else:
       if atmz.Usefulness > 0: atmz.Usefulness -= 1
       atmz.Count = max(atmz.Count, 0)
```

Проверить перед реализацией, что `Count` в isida **действительно используется** в конкурсе штатных: `ReconcileStaffAfterNegativeUsefulnessNoLock` сортирует по `Count`, затем по `Usefulness` (`:543-545`) — да, используется, значит механика осмысленна.

### 3.3. Реализация

1. `AutomatizmConsolidationService`: добавить `GetReliabilityStep(int stage)` и `TryPassivate(Automatizm, int effect, int stage)`; `GetInitialUsefulness` свести к `0` для `Default` и `Shift` (кроме `Echo`, где уже 0). Проверить, что от этого не ломаются тесты стадий 2/3 — если ломаются, числа оставить и менять только порог пассивации.
2. `AutomatismResultTracker.UpdateAutomatizmUsefulness`: заменить линейный инкремент на `TryPassivate` при отрицательной оценке; положительную оставить линейной (`+= assessment`), но с шагом `GetReliabilityStep` — решение принять по сценарным тестам, зафиксировать в комментарии.
3. `AfterAutomatizmUsefulnessUpdated` / `ReconcileStaffAfterNegativeUsefulnessNoLock`: **не менять** — снятие штатности при `Usefulness < 0` остаётся, но теперь до −1 нужно дойти через `TryPassivate`.
4. Логирование: расширить существующую строку `Автоматизм {0}: полезность {1} → {2}` полями `count`, `step`, `effect` (по образцу `[UsefulnessDiag]` из Go — но только формат, не значения).
5. Проверить `MirrorAutomatizmService.cs:498-502` (`shiftUsefulness`) и `ConditionedReflexToAutomatizmConverter.cs:617-621` — там прямое присвоение `Usefulness`. Решить, переводить ли их на `GetInitialUsefulness`; по умолчанию — оставить, зафиксировать в комментарии причину.

### 3.4. Риски

- **Изменение баланса стадий 2/3.** Это самое чувствительное место: стадия 2 сейчас жёстко закрепляет. Сначала включить механику только для стадий ≥ 4 (флаг), убедиться, что стадии 2/3 ведут себя как раньше, затем распространить.
- **Калибровка.** Числа 5/2/1 — гипотеза. Обязательный шаг: прогон сценарных тестов до/после, фиксация метрик (`DEBUG_CASEBOOK`-стиль: сколько автоматизмов пассивируется за прогон, сколько остаётся штатными).
  *Статус 2026-12-13 (случай 52):* калибровка **отложена решением оператора**. Введены только единицы измерения запаса: `GetToleratedNegatives(stage)` = 2 / 3 / 4 (сколько слабых негативов автоматизм переживает на стадиях 2 / 3 / 4+) и `GetMaxCount(stage) = GetToleratedNegatives(stage) * GetReliabilityStep(stage)` (заполнение запаса при создании, потолок при подтверждениях) → 10 / 6 / 4. Порог пассивации единый — `Count < 0`. При отладке менять числа (`GetToleratedNegatives`, значения `GetReliabilityStep`), форму правила не трогать (иначе отменится E56). Первый замер — сценарный прогон `Scenario_10.dat`: ожидаются `Aut=1` на шагах 7/10/13/16/19/25 и `Aut=5`, `Use=2` на шаге 28 (стадия 2, терпение 2 — поведение совпадает с прежним линейным).

### 3.5. Тесты (пункт 3)

`tests\Isida.Tests\AutomatizmReliabilityTests.cs`:
- новый автоматизм (`Usefulness = 0`, `Count = 0`), эффект −1, стадия 2 → пассивирован;
- то же, стадия 4 → **не** пассивирован, `Count` не уходит в минус;
- эффект −6 на любой стадии → пассивирован;
- серия из трёх откликов −1 на стадии 4 → всё ещё не пассивирован (инерция);
- положительный отклик возвращает `Usefulness` вверх, `Count` растёт по шагу;
- `ReconcileStaff...` выбирает нового штатного только после реальной пассивации.

---

## Порядок выполнения и критерии готовности

| Шаг | Содержание | Готово, когда | Статус |
|---|---|---|---|
| 0 | Приложение А: инвентаризация предусловий | таблица заполнена, дубли помечены | ✅ выполнено 2026-12-13 |
| 1 | Пункт 2: `AutomatizmExecutionGate` + enum + встраивание | сборка Debug без ошибок; тесты гейта зелёные; дубли удалены | ✅ выполнено (`AutomatizmExecutionGate.cs`, `AutomatizmExecutionGateTests.cs`, 18 методов) |
| 2 | Пункт 2.5: метка уровня в `ActionActivationSource` | новые значения используются, старые не изменены | ✅ выполнено (`AutomatizmLevel1=6`, `AutomatizmLevel2=7`, `AutomatizmThinking=8`) |
| 3 | Пункт 1: арбитраж `ProcessLevel1` | тесты арбитража зелёные; сценарные тесты — без регрессий | ✅ выполнено (`AutomatizmLevel1Arbitration.cs`, `TryGetStaffPrognosis`) |
| 4 | Пункт 3: `GetReliabilityStep` / `TryPassivate` | тесты надёжности зелёные; стадии 2/3 не изменились | ✅ выполнено (`AutomatizmReliabilityTests.cs`, 14 методов) |
| 5 | Сверка с Go по контрольному списку | расхождения описаны в этом файле, каждое — с решением «принять/отклонить/отложить» | ✅ выполнено (Приложение Б, итоги ниже) |

**Итог проверки (2026-12-13):** `dotnet build isida.csproj -c Debug --no-restore` → 0 warning / 0 error; `dotnet test tests/Isida.Tests/Isida.Tests.csproj --no-restore` → **842/842**, пропущено 0 (из них 48 новых: 18 `AutomatizmExecutionGateTests` + 14 `AutomatizmReliabilityTests`, с учётом `[InlineData]`). Случай записан в `DEBUG_CASEBOOK_1.md` (случай 51), эвристика E55, ревизия — в `DEBUG_CASEBOOK_REVISION.md`.

---

## Отклонения от исходного плана (зафиксировано по факту реализации)

| Пункт плана | Как планировалось | Как сделано | Причина |
|---|---|---|---|
| 2.2, члены enum `WaitingForOperatorEval`, `ChainActive` | включить в `AutomatizmBlockReason` | **не введены** | окно ожидания открывается на вызывающих сайтах (`PsychicSystem.cs:891-900`), активная цепочка — состояние `AutomatismExecutionService` (`_activeChain`). Гейт статический; протаскивать чужое состояние — либо `.Instance` (запрещено), либо сервис в сигнатуре ради одного флага. Оба инварианта остались у владельцев |
| 2.4 п.2, `ExecuteAdaptiveActions` | удалить проверку `HostEnvironmentDegraded` как дубль | **оставлена** | метод вызывается и рефлексами, не только автоматизмами — это второй рубеж для неавтоматических вызовов |
| 2.4 п.3 | убрать проверки сна с `:479`, `:526` | выполнено | — |
| 3.3 п.1, `GetInitialUsefulness` | свести к 0 для `Default`/`Shift` | **оставлено 2/1/0 по стадиям** | `CreateNewAutomatizm_Stage2_*_UsefulnessIsTwo` падал: стадия 2 обязана закреплять новый автоматизм с `Usefulness = 2`. План сам это предусматривал («если ломаются, числа оставить») |
| 3.2, шаг надёжности | применять к `Usefulness` | **применяется к `Count`** | шаг 5 на `Usefulness` означал бы пассивацию от первого слабого негатива — инерции нет. `Count` сортирует конкурс штатных (`ReconcileStaffAfterNegativeUsefulnessNoLock:543-545`), то есть шаг именно там осмыслен |
| 1.2, «прогноза нет → `needThinkingAboutAutomatizm = true`» | ставить флаг наблюдения | **флаг не ставится** | `NeedThinkingAboutAutomatizm` — рабочий триггер `ThinkingCyclesSystem` (выход из idle), а не метка наблюдения: в обычном диалоге без эпизодических правил запускал бы перебор инфо-функций на каждом стимуле |
| 1.3 п.3 | при негативном прогнозе вызывать `TryPassivate` (заглушка → замена) | сразу итоговая форма | пункт 3 реализован в том же заходе |
| 1.5, `ProcessLevel1ArbitrationTests.cs` | тест на уровне `PsychicSystem` | **тест на уровне `AutomatizmLevel1Arbitration`** | `ProcessLevel1` приватный и требует собранного движка; таблица решений вынесена в отдельный тип и покрыта напрямую. Сквозной сценарий L1 покрывается сценарными прогонами |
| 3.3 п.5, `MirrorAutomatizmService.cs:498-502`, `ConditionedReflexToAutomatizmConverter.cs:617-621` | решить, переводить ли на `GetInitialUsefulness` | **оставлено прямое присвоение** | это не «начальная полезность нового автоматизма», а точечная коррекция уже существующего сценария; перевод изменил бы смысл |
| 3.4, «сначала только стадии ≥ 4 за флагом» | поэтапное включение | **включено сразу для всех стадий** | правило `TryPassivate` построено так, что стадия 2 пассивируется по накопленному `Count`, а не по любому негативу; регресс-тесты стадий 2/3 зелёные (`NotifyMotorCompletedEvaluationTests`, `CreateNewAutomatizm_Stage2_*`) |
| 3.2, порог пассивации `stage == 2 && Count < 0` / `Usefulness == 0 && Count == 0` | два порога, один из них стадийный | **дополнено случаем 52: единый порог `Count < 0` для всех стадий** | порог по `Usefulness <= 0` на стадиях ≤ 3 был теневым вторым порогом и гасил автоматизм от двух слабых негативов вместо трёх (Scenario_10, пульсы 47/53). Плюс `Count` теперь инициализируется при создании (`GetInitialCount`) и имеет потолок (`GetMaxCount`) |
| 3.2, запас надёжности | «2 промаха × шаг» на всех стадиях | **терпение растёт со стадией: `GetToleratedNegatives` = 2 / 3 / 4** | при константном терпении шаг сокращался в пороге `Count < 0`, и число гасящих промахов было одинаковым (3) — стадийной инерции не возникало, `Count` лишь масштабировал шкалу |
| 3.3 п.2, позитивная ветка `UpdateAutomatizmUsefulness` | линейный рост с шагом стадии | **дополнено случаем 52: `Count` растёт с потолком `GetMaxCount(stage)`** | без потолка подтверждения делали бы пассивацию недостижимой (лог: `count 0 → 5/10/15/20` без изменения) |


Команды (из `AGENTS.md`):

```
dotnet build "isida.csproj" -c Debug --no-restore
dotnet restore tests\Isida.Tests\Isida.Tests.csproj
dotnet test tests\Isida.Tests\Isida.Tests.csproj --no-restore
```

Обязательно:
- новые файлы — вручную в `isida.csproj` (не SDK-style);
- `CS1591`/`CS1573` — ошибки, все новые публичные члены с XML-комментариями;
- UTF-8 без BOM для `.cs` и этого `.md`; `DEBUG_CASEBOOK_*.md` — с BOM;
- после исправлений — запись случая в `DEBUG_CASEBOOK_1.md` по регламенту проекта.

---

## Приложение А. Инвентаризация предусловий (заполнено на шаге 0; статус столбца «Оставить» — фактический по итогам шага 1)

| # | Условие | Файл:строка (до правки) | Тип (системное / предметное) | Дубль | Итог |
|---|---|---|---|---|---|
| 1 | сон, `SuppressExternalMotor` | `PsychicSystem.cs:1630` | системное | | ✅ в гейте (`SuppressExternalMotor` → `Sleep`) |
| 2 | сон, `:479` | `PsychicSystem.cs:479` | системное | дубль 1 | ✅ удалено |
| 3 | сон, `:526` | `PsychicSystem.cs:526` | системное | дубль 1 | ✅ удалено |
| 4 | `HostEnvironmentDegraded` | `PsychicSystem.cs:1638` | системное | | ✅ в гейте (`HostDegraded`) |
| 5 | `HostEnvironmentDegraded` | `AutomatismExecutionService.cs:220` | системное | дубль 4 | ✅ удалено |
| 6 | `HostEnvironmentDegraded` | `AutomatismExecutionService.cs:334` (`ExecuteAdaptiveActions`) | системное | дубль 4 | ⚠️ **оставлено** как второй рубеж: метод публичный и вызывается из `ReflexExecutionService.cs:100`, `:150`, `:233` — то есть рефлексами тоже. Подтверждено grep в HEAD |
| 7 | `Usefulness < 0` | `PsychicSystem.cs:1647` | предметное | | ✅ в гейте (`NegativeUsefulness`) |
| 8 | `Usefulness < 0` | `AutomatismExecutionService.cs:231` | предметное | дубль 7 | ✅ удалено |
| 9 | `automatizm == null` | `PsychicSystem.cs:1627` | системное | | ✅ в гейте (`NullAutomatizm`) |
| 10 | `automatizm == null` | `AutomatismExecutionService.cs:227` | системное | дубль 9 | ✅ удалено |
| 11 | `ActionsImage == null` | `AutomatismExecutionService.cs:235` | предметное | | ✅ в гейте (`MissingActionsImage`) |
| 12 | пустые действия без фразы | `AutomatismExecutionService.cs:243` | предметное | | ✅ в гейте (`EmptyActions`) |
| 13 | `DefaultAdaptiveActionId <= 0` | `AutomatismExecutionService.cs:249` | предметное | | ✅ в гейте (`NoDefaultAdaptiveAction`) |
| 14 | окно ожидания оператора | отсутствует в точке запуска | предметное | | ❌ **не введено** — состояние принадлежит вызывающим сайтам (`PsychicSystem.cs:891-900`); в гейт не тащится (см. «Отклонения») |
| 15 | повторный запуск на том же пульсе | отсутствует | предметное | | ⚠️ введено **узко**: `DuplicateInSamePulse` = тот же ID на том же пульсе. «Любой второй запуск на пульсе» (как в Go) не введён — сломал бы зеркало/эхо ст.3 и цепочки |
| 16 | активная цепочка | `AutomatismExecutionService` (`_activeChain`) | предметное | | ❌ **не введено** — состояние сервиса, гейт его не видит |
| 17 | режим наблюдения | `AppGlobalState.ObservationMode` | системное | не влияет | нет (без изменений) |
| 18 | режим обучения | `AppGlobalState.TeachingMode` | системное | не влияет | нет (без изменений) |

Косвенные подавления, зафиксированные при инвентаризации и **не** внесённые в гейт: `_pendingChainActivation`, `IsAutomatizmChainActive`, `_currentAutomatizmId`, `WasRunPurposeActionFunc` (в isida отсутствует — см. Приложение Б), `MentalReasonBlocing` (в isida отсутствует).

Итог: из 16 предметных/системных строк 12 собраны в гейте, 2 осознанно оставлены у владельцев (#14, #16), 1 оставлена как второй рубеж (#6), 1 введена в урезанной форме (#15).

---

## Приложение Б. Контрольный список сверки с Go (выполнено 2026-12-13)

Сверка велась по фактическому коду Go (`D:\Программы\BOT\brain\psychic\automatizm_actions.go`, `automatizm_corrections.go`, `understanding.go`) и isida в HEAD после правок. Столбец «Решение» — итоговый, не плановый.

| Механизм Go | Где в Go | Есть в isida после доработки? | Решение |
|---|---|---|---|
| `MotorTerminalBlocking` | `automatizm_actions.go:36`, проверки `:91`, `:120` | да, `AutomatizmExecutionContext.SuppressExternalMotor` → `AutomatizmBlockReason.Sleep` | **Отложить.** Семантика различается: Go блокирует «во сне **или произвольно**» (флаг поднимается и при произвольном действии, `notAllowReflexRuning` — отдельный флаг). В isida `SuppressExternalMotor` — только сон. Расширять до «произвольного действия» без отдельной задачи нельзя: это сломает запуск автоматизма из мышления. |
| `LastRunAutomatizmPulsCount > 0` | `:126`, присвоение `:255` | да, `AutomatizmBlockReason.DuplicateInSamePulse` + `AppGlobalState.LastRunAutomatizmPulsCount` (`AppGlobalState.cs:337`) и `WaitingForOperatorEvaluation` (`:1055`) | **Принять частично.** Go блокирует **любой** второй запуск на пульсе; isida — только тот же автоматизм (`DuplicateInSamePulse`). Расширение до «любой второй» отложено: зеркало/эхо стадии 3 и цепочки запускаются в том же пульсе штатно, гейт заблокировал бы их. Флаги `WaitingForOperatorEvaluation`/`LastRunAutomatizmPulsCount` согласованы (оба ставятся в `StartWaitingForOperatorEvaluation`). |
| `wasRunPurposeActionFunc` | `:130` | нет (grep: ноль вхождений) | **Отложить.** В isida ментальный запуск не помечается отдельным флагом; аналог потребует своего состояния в `MentalReasonBlocing`-слое. |
| `NotAllowAnyActions` | `:136` | нет (grep: ноль вхождений) | **Отложить** до задачи о «тихом сохранении памяти». |
| `am.Usefulness < 0 && am.BranchID > 0` | `:146` | да, `AutomatizmBlockReason.NegativeUsefulness`, но **без** условия ветки | **Отклонить условие ветки.** В isida ветка — это `BranchID` узла дерева, и пробные/общие автоматизмы создаются с `BranchID = 0`; копирование условия оставило бы блокировку только для привязанных, а бесхозные «плохие» продолжали бы исполняться. Текущее правило (любой `Usefulness < 0`) — строже и соответствует случаю 40. |
| пустой результат действия → `deleteAutomatizm` | `:152-156` | нет: только отказ (`AutomatizmBlockReason.EmptyActions`) | **Отложить.** Удаление сущности — отдельное продуктовое решение (ср. случай 40: удаление убрано, оставлена блокировка). |
| `levelOfRunAutomatizm` | `:192`, `:204` | да, `AutomatizmExecutionContext.Level` + `ActionActivationSource.AutomatizmLevel1/2/Thinking` | **Принять** (п.2.5). |
| `checkAutomatizm` (выбор безопасной альтернативы) | `mental_automatizm_INFO_functions.go`, `automatism_tree_func.go:248` | нет | **Отложить:** требует `isDangerousImportans`/`ModelAutomatism`, которых в isida нет. |
| `getPrognoze` + `passivationAutomatizm` по прогнозу | `understanding.go:318-340` | да, `TryGetStaffPrognosis` + `AutomatizmLevel1Arbitration.Decide` + `TryPassivate` | **Принять.** Важное уточнение по факту: в Go прогноз считается **в спокойной ситуации** (`!veryActualSituation && !danger && !isUnrecognizedPhrase`), а НЕ при `veryActualSituation` — исходная формулировка плана расходилась с прототипом; реализовано по прототипу (прогноз при `!Danger`). Два расхождения зафиксированы ниже. |
| `EvolushnStageAtmzCount` | `automatizm_corrections.go:37` | да, `AutomatizmConsolidationService.GetReliabilityStep` | **Принять форму, числа — отложить до калибровки.** См. расхождение Б.1. |
| `passivationAutomatizm` пороги | `automatizm_corrections.go:172-195` | да, `AutomatizmConsolidationService.TryPassivate` | **Принять форму, два порога отклонены.** См. расхождения Б.2, Б.3. |
| `infoFunc31` (провокация) | `mental_automatizm_INFO_functions.go` | мёртвая ветка | **Отложить:** отдельная задача (нужен класс правил `Trigger == 0`). |
| `IsPsychicGameMode` | `transfer\transfer.go:14`, потребители `automatizm_actions.go:278`, `:453`, `:541`, `cerebellum*.go` | нет | **Отложить:** кандидат в основу режима «предложение → подтверждение»; в isida роль «не корректировать действия» выполняет `AppGlobalState.ObservationMode`/`TeachingMode`, но они не блокируют исполнение (см. Приложение А, строки 17–18). |

### Расхождения по числам и условиям (найдены при сверке, решения приняты)

**Б.1. Шаг надёжности для негатива вдвое больше, чем в Go.**
В Go `EvolushnStageAtmzCount(stepType)` при `stepType == false` (негатив) делит шаг на 2: стадия 2 → `5/2 = 2`, стадия 3 → `2/2 = 1`, иначе `1`. В isida `GetReliabilityStep` возвращает 5/2/1 и применяется **и к негативу, и к позитиву**. То есть негативный отклик в isida расходует надёжность вдвое быстрее.
*Решение:* **отложить** — числа объявлены гипотезой и подлежат калибровке по сценарным прогонам (п.3.4 плана). Если калибровка покажет избыточную пассивацию на стадии 2, вводить `stepType`-параметр, а не менять общую формулу. Зафиксировано как риск, а не как дефект.
*Уточнение 2026-12-13 (случай 52).* Расход `Count` в `TryPassivate` сделан симметричным набору: `Count -= GetReliabilityStep(stage)` (ранее шаг стадии применялся только к набору). Поэтому «вдвое меньший негативный шаг» в isida теперь означает именно **медленный расход запаса**, а не отдельную единицу измерения. При калибровке менять надо числа (`GetToleratedNegatives`, значения `GetReliabilityStep`), а не форму правила.

**Б.2. Двойной расход `Count` в «слабой» ветке Go — отклонён.**
В Go в ветке «не очень сильный эффект» при `Usefulness > 0` выполняется и `Usefulness -= 1`, и `Count--` **после** уже сделанного `Count -= step`. В isida `Count` уменьшается один раз (на шаг), `Usefulness` — на 1.
*Решение:* **отклонить** двойной расход — он усиливает пассивацию ровно в том месте, где случай 51 её ослабляет, и противоречит цели «инерция вместо мгновенного отбрасывания».

**Б.3. Условие «ноль убеждённости» привязано к стадии, а не к паре (Usefulness, Count).**
В Go немедленная пассивация при `(Usefulness == 0 && Count == 0)` не зависит от стадии. В isida — `stage <= 3 && Usefulness <= 0`.
*Решение:* **принять отклонение.** Условие Go на стадии 4+ пассивировало бы проверенный автоматизм при исчерпании счётчика — это и был исходный дефект линейного `±1` (случай 51, звено 3). Стадийная привязка сохраняет инерцию на зрелых стадиях и оставляет быстрое отбрасывание на стадиях закрепления.
*Замена 2026-12-13 (случай 52).* Стадийное условие **убрано**: порог пассивации стал единым для всех стадий — `Count < 0` (`Usefulness = -1`, `Count = 1`). Причина: `stage <= 3 && Usefulness <= 0` делал `Usefulness` теневым вторым порогом, и на стадии 2 автоматизм гас от двух слабых негативов (2 → 1 → 0), тогда как прежнее линейное поведение требовало трёх — сценарий `Scenario_10` дал расхождения на пульсах 47 и 53. Инерция на зрелых стадиях теперь обеспечивается не формой условия, а ЧИСЛАМИ запаса: `GetToleratedNegatives(stage)` = 2 / 3 / 4 (стадии 2 / 3 / 4+), `GetMaxCount(stage) = GetToleratedNegatives(stage) * GetReliabilityStep(stage)` → 10 / 6 / 4. То есть стадия 2 гасит на третьем промахе, стадия 3 — на четвёртом, стадия 4+ — на пятом. Стадийно-зависимый ПОРОГ отклонён как вариант: на 4+ он делал бы автоматизм неубиваемым. Разбор — случай 52, эвристика E56.
*Уточнение к замене (вариант B).* Первая версия запаса была «2 промаха × шаг» на всех стадиях — шаг сокращался в пороге `Count < 0`, и число гасящих промахов было одинаковым (3) везде: `Count` не менял поведение затухания и стадийной инерции не давал. Поэтому терпение вынесено в отдельную функцию `GetToleratedNegatives`. Калибровать теперь можно независимо: терпение (сколько промахов) и шаг (в каких единицах).

**Б.4. В Go пассивация по прогнозу передаёт фиксированный `-1`, в isida — фактический `eff`.**
`understanding.go:337`: `passivationAutomatizm(resA, -1)`. В isida `ProcessLevel1` передаёт `eff` из прогноза.
*Решение:* **принять отклонение.** Фиксированный `-1` никогда не проходит порог `effect < -5`, то есть сильный негативный прогноз в Go пассивирует только через счётчик. Передача фактического `eff` сохраняет порог «катастрофа не обсуждается» осмысленным. Заодно `TryPassivate` вызывается и из `UpdateAutomatizmUsefulness`, где эффект известен по-настоящему.

**Б.5. В Go прогноз отключается при нераспознанной фразе — в isida аналога нет.**
`understanding.go:320`: `!isUnrecognizedPhraseFromAtmtzmTreeActivation`. В isida флаг существует только как приватное поле `ActionsImagesSystem._isUnrecognizedPhraseFromAtmtzmTreeActivation` (`ActionsImagesSystem.cs:421`, читается в `:478`) и наружу не выведено.
*Решение:* **отложить.** Пункт 1.3 п.5 плана требовал учесть этот флаг, но вывести его без нарушения инкапсуляции нельзя, а добавлять публичный геттер ради одного условия — расширять API `ActionsImagesSystem`. Практический риск ограничен: при нераспознанной фразе `stimulusActionsImageId` обычно нулевой, и прогноз не считается по естественной причине (`accuracy = 0`). Записано как кандидат в отдельную задачу.

