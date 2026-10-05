# SingletonDI

**SingletonDI** — это библиотека для декларативного управления singleton-зависимостями в .NET. Инструмент заменяет ручную регистрацию сервисов и настройку DI-контейнеров на систему атрибутов. Библиотека автоматически формирует граф зависимостей, управляет порядком создания объектов, их асинхронной инициализацией и корректным освобождением ресурсов. Строгий контроль на этапе компиляции гарантирует отсутствие типичных ошибок связывания во время выполнения приложения.
## Возможности

- **Декларативное описание зависимостей** — внедрение и предоставление сервисов настраивается через атрибуты `[SingletonDIProvide]` и `[SingletonDIConsume]` непосредственно в коде классов, без централизованных модулей регистрации.
- **Отсутствие Reflection в runtime** — весь код для инстанцирования и внедрения генерируется на этапе сборки, что обеспечивает скорость выполнения на уровне прямого вызова конструкторов.
- **Асинхронная инициализация** — поддержка методов `Task` или `ValueTask` `InitializeAsync()` для сервисов, требующих I/O операций при старте (подключение к БД, чтение конфигураций, сетевые запросы).
- **Параллельный запуск** — сервисы, находящиеся на одном уровне графа зависимостей (не зависящие друг от друга), инициализируются параллельно для минимизации времени старта приложения.
- **Автоматическое разрешение зависимостей** — встроенная топологическая сортировка сначала создаёт экземпляры зависимостей, а `InitializeAsync` каждого уровня запускается только после завершения всех нижних уровней.
- **Compile-time валидация графа** — выявление циклических зависимостей, отсутствующих провайдеров и конфликтов имен происходит на этапе компиляции, предотвращая падения (runtime errors) при запуске приложения.
- **Управление жизненным циклом** — автоматическое отслеживание объектов, реализующих `IDisposable` и `IAsyncDisposable`, с освобождением уровней графа в обратном порядке при завершении работы.
- **Композиция между проектами** — composition root объединяет публичных провайдеров из транзитивных сборок, подключённых через `ProjectReference` или `PackageReference`; общие контракты позволяют библиотекам использовать реализации, зарегистрированные приложением.
- **Потокобезопасность** — сгенерированный код обеспечивает безопасный доступ к экземплярам синглтонов при работе в многопоточной среде.

## Установка

NuGet:

|Package|Download|
|-|-|
|SingletonDI|[![NuGet](https://img.shields.io/nuget/v/SingletonDI.svg)](https://www.nuget.org/packages/SingletonDI) [![NuGet](https://img.shields.io/nuget/dt/SingletonDI.svg)](https://www.nuget.org/packages/SingletonDI)

```bash
dotnet add package SingletonDI
```

## Быстрый старт

### 1. Объявление singleton-провайдеров

```csharp
using SingletonDI.Attributes;

// Простой singleton с синхронной инициализацией (через конструктор)
[SingletonDIProvide]
public class DatabaseService
{
    public string ConnectionString { get; private set; }

    public DatabaseService()
    {
        // Код инициализации выполняется при создании экземпляра
        ConnectionString = "Server=localhost;Database=MyApp;Connected=true";
    }
}

// Singleton с асинхронной инициализацией
[SingletonDIProvide]
public class UserService
{
    public string UserName { get; private set; }

    public async Task InitializeAsync()
    {
        // Асинхронная загрузка данных
        await LoadUserDataAsync();
        UserName = "LoadedUser";
    }
}
```

### 2. Объявление потребителей

```csharp
[SingletonDIConsume(typeof(DatabaseService), typeof(UserService))]
public partial class OrderController
{
    public void ProcessOrder()
    {
        // Доступ к синглтонам через сгенерированные свойства
        Console.WriteLine($"Database: {DatabaseServiceInstance.ConnectionString}");
        Console.WriteLine($"User: {UserServiceInstance.UserName}");
    }
}
```

### 3. Инициализация при старте приложения

```csharp
using SingletonDI.Generated;

public static class Program
{
    public static async Task Main(string[] args)
    {
        // Инициализация всех синглтонов с автоматической регистрацией shutdown-обработчиков
        await SingletonDIInitializer.InitializeAsync();

        // Теперь можно использовать потребителей
        var controller = new OrderController();
        controller.ProcessOrder();
    }
}
```

## Композиция между проектами

Библиотека может использовать провайдер, реализованный исполняемым приложением, без прямой ссылки на его реализацию. Поместите контракт в нижнеуровневый проект Contracts, на который ссылаются и библиотека, и приложение.

### Shared.Contracts/IDatabaseService.cs

```csharp
namespace Shared.Contracts;

public interface IDatabaseService
{
}
```

### ConsumerLibrary/Repository.cs

```csharp
using Shared.Contracts;
using SingletonDI.Attributes;

namespace ConsumerLibrary;

[SingletonDIConsume(typeof(IDatabaseService))]
public partial class Repository
{
    public IDatabaseService GetService()
    {
        return IDatabaseServiceInstance;
    }
}
```

Среди проектов решения библиотека-потребитель ссылается только на `Shared.Contracts`; она также ссылается на SingletonDI, но не на приложение или `DatabaseService`. Сгенерированное свойство `IDatabaseServiceInstance` разрешает общий контракт после инициализации общего реестра приложением.

### RootApp.csproj

Исполняемый проект, владеющий полным графом зависимостей, явно opt-in-ом становится composition root:

```xml
<PropertyGroup>
  <OutputType>Exe</OutputType>
  <SingletonDICompositionRoot>true</SingletonDICompositionRoot>
</PropertyGroup>
<ItemGroup>
  <CompilerVisibleProperty Include="SingletonDICompositionRoot" />
</ItemGroup>
```

### RootApp/DatabaseService.cs

```csharp
using Shared.Contracts;
using SingletonDI.Attributes;

namespace SingletonDI.InterProjectFixtures.RootApp;

[SingletonDIProvide(ServiceType = typeof(IDatabaseService))]
public sealed class DatabaseService : IDatabaseService
{
}
```

При установленном свойстве root рекурсивно анализирует свои metadata references, импортирует публичных провайдеров, проверяет полный граф сервисов и запускает registration module каждой подключённой provider-сборки до вызова `InitializeAsync()`. `ProjectReference` и `PackageReference` поддерживаются одинаково. Непубличные провайдеры из подключённых сборок импортируются, если объявляющая сборка называет root другом через `InternalsVisibleTo`, и пропускаются иначе; вложенный непубличный провайдер пропускается в обоих случаях. Provider-пакет без сгенерированного assembly marker `SingletonDIProviderModuleAttribute` отклоняется с `DM0020`.

Приложение регистрирует `DatabaseService` по двум ключам: concrete type и `IDatabaseService`. Оба ключа разрешают один и тот же объект. Имя свойства contract-потребителя вычисляется из типа контракта (`IDatabaseServiceInstance`), а не из `PropertyName` провайдера: библиотека, видящая только контракт, не может анализировать объявление провайдера в приложении. В самом приложении могут одновременно использоваться concrete- и contract-доступ.

Одно-проектному приложению `SingletonDICompositionRoot` не требуется.

## Атрибуты

### [SingletonDIProvide]

Маркирует класс как singleton-провайдер. Сгенерированные registration-делегаты создают его экземпляр, а runtime управляет его жизненным циклом.

```csharp
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class SingletonDIProvideAttribute : Attribute
{
    /// <summary>
    /// Опциональное пользовательское имя свойства для доступа к синглтону.
    /// </summary>
    public string? PropertyName { get; }

    /// <summary>
    /// Контракт сервиса, предоставляемый провайдером.
    /// </summary>
    public Type? ServiceType { get; set; }

    public SingletonDIProvideAttribute(string? propertyName = null)
    {
        PropertyName = propertyName;
    }
}
```

**Свойства и параметры:**
- `propertyName` (опционально) — пользовательское имя свойства для concrete-доступа в потребителях. Если не указано, используется имя `{TypeName}Instance`
- `ServiceType` (опционально) — reference type, которому назначается провайдер и который доступен его сборке; провайдер регистрируется по этому контракту и по своему concrete type, причём оба ключа разрешают один и тот же экземпляр

**Требования:**
- Применим только к `class`
- Класс должен иметь публичный конструктор без параметров
- Класс не должен быть `abstract`
- Не наследуется (каждый класс должен быть явно помечен)
- Один провайдер может объявить не более одного `ServiceType`

**Инициализация:**
- Для синхронной инициализации используйте конструктор без параметров
- Для асинхронной инициализации реализуйте метод без параметров `Task InitializeAsync()` или `ValueTask InitializeAsync()`
- Инициализатор связывается по правилам поиска членов C#, поэтому унаследованный от базового типа тоже используется, а перегрузки могут сосуществовать: пригодный метод без параметров побеждает в любом порядке объявления
- Непригодное объявление в *базовом* типе не диагностируется: его не владеет автор провайдера и не может переименовать. Провайдер регистрируется без инициализатора и без диагностики, поэтому член базового типа, похожий на инициализатор, но непригодный, например `protected` или `static`, молча не вызывается. Переопределите его в провайдере, чтобы он учитывался.

**Примеры:**

```csharp
// Синхронная инициализация через конструктор
[SingletonDIProvide]
public class MyService 
{ 
    public MyService()
    {
        // Инициализация
    }
}

// Асинхронная инициализация через ValueTask
[SingletonDIProvide]
public class DataService
{
    public async ValueTask InitializeAsync()
    {
        // Асинхронная инициализация
    }
}
```

Провайдер может предоставить общий контракт, не связывая библиотеку-потребитель со своей реализацией:

```csharp
[SingletonDIProvide(ServiceType = typeof(IDatabaseService))]
public sealed class DatabaseService : IDatabaseService
{
}

[SingletonDIConsume(typeof(IDatabaseService))]
public partial class Repository
{
}
```

`ServiceType` должен быть reference type, которому назначается провайдер. Consumer может зависеть от этого контракта без ссылки на сборку реализации; исполняемый composition root проверяет, что контракт сопоставлен ровно одному провайдеру. Имена contract-свойств вычисляются из типа контракта и dependency set конкретного consumer, а не из `PropertyName` провайдера. Если свойство не задано, провайдер регистрируется только по concrete type.

**Имена свойств:**

По умолчанию генератор создаёт свойства с суффиксом `Instance`:

```csharp
[SingletonDIProvide]
public class DatabaseService { }

[SingletonDIConsume(typeof(DatabaseService))]
public partial class OrderService
{
    public void Process()
    {
        // Доступ через DatabaseServiceInstance
        var db = DatabaseServiceInstance;
    }
}
```

С параметром `propertyName` можно указать пользовательское имя:

```csharp
[SingletonDIProvide("_db")]
public class DatabaseService { }

[SingletonDIConsume(typeof(DatabaseService))]
public partial class OrderService
{
    public void Process()
    {
        // Доступ через пользовательское имя _db
        var db = _db;
    }
}
```

Для любой contract-зависимости имя генерируется из типа контракта, а пользовательский `PropertyName` провайдера не используется. Это особенно важно для библиотеки-потребителя, которая не может анализировать объявление провайдера:

```csharp
[SingletonDIProvide("db", ServiceType = typeof(IDatabaseService))]
public sealed class DatabaseService : IDatabaseService { }

[SingletonDIConsume(typeof(IDatabaseService))]
public partial class Repository
{
    public IDatabaseService GetService() => IDatabaseServiceInstance;
}
```

Здесь `IDatabaseServiceInstance` — свойство контракта, а потребитель, видящий concrete provider, может использовать `db`. Если короткие имена зависимостей одного потребителя конфликтуют, применяется существующее разрешение имён через namespace.

### [SingletonDIConsume]

Маркирует класс как потребителя singleton-зависимостей. Генератор создаст свойства для доступа к указанным синглтонам.

```csharp
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, 
                AllowMultiple = true, Inherited = true)]
public sealed class SingletonDIConsumeAttribute : Attribute
{
    public Type[] Dependencies { get; }
    
    public SingletonDIConsumeAttribute(params Type[] dependencies)
    {
        Dependencies = dependencies;
    }
}
```

**Требования:**
- Класс должен быть объявлен как `partial`
- Каждая зависимость должна быть видимым `[SingletonDIProvide]`-типом или поддерживаемым interface/abstract contract; composition root проверяет, что для запрошенного контракта существует ровно один провайдер
- Нельзя указывать сам класс в списке зависимостей (self-reference)
- Нельзя дублировать типы в списке зависимостей; повтор между разными атрибутами считается дубликатом и даёт DM0010
- Зависимость, которую потребитель нигде не читает, сообщается как подсказка (DM0036) и удаляется её исправлением кода
- Атрибут можно применять несколько раз (`AllowMultiple = true`). Каждое вхождение добавляет свои зависимости в порядке объявления, поэтому несколько атрибутов эквивалентны одному атрибуту со всеми их типами
- Наследуется (`Inherited = true`) — производный потребитель читает те же сгенерированные зависимости через базовый тип, не повторяя атрибут; само производное объявление не проверяется и не получает собственных сгенерированных членов, поэтому DM0007, DM0026 и DM0029 к нему не применяются. Провайдерская сторона действительно наследует атрибут для проверки

```csharp
[SingletonDIConsume(typeof(DatabaseService), typeof(UserService))]
public partial class OrderController { }
```

Несколько атрибутов дают тот же результат:

```csharp
[SingletonDIConsume(typeof(DatabaseService))]
[SingletonDIConsume(typeof(UserService))]
public partial class OrderController { }
```

### Разрешение конфликтов имён

При конфликте имён типов (например, `Foo.Bar` и `Baz.Bar`) генерируются имена с префиксом пространства имён.

## Совместимость пакета

Версия `1.3.0` целится в `net10.0`. Сгенерированный исходный код требует C# 9 или новее; объявления consumer в file-scoped namespace требуют C# 10 или новее.

Пакет размещает сборки генератора и рефакторинга в `analyzers/dotnet/cs`, поэтому они подключаются автоматически через ссылку на пакет `SingletonDI`.

## API SingletonDIInitializer

Runtime-часть SingletonDI предоставляет общепроцессный класс `SingletonDIInitializer`. Сгенерированные provider-модули регистрируются в этом runtime-реестре, а сгенерированные свойства потребителей разрешают сервисы из него.

### InitializeAsync

```csharp
public static Task InitializeAsync(
    bool registerShutdownHandlers = true,
    CancellationToken cancellationToken = default)
```

Инициализирует все синглтоны в правильном порядке (топологическая сортировка по зависимостям).

**Параметры:**
- `registerShutdownHandlers` (по умолчанию `true`):
  - `true` — автоматически регистрирует обработчики shutdown для корректного освобождения ресурсов при завершении приложения
  - `false` — не регистрирует обработчики (для сценариев с ручным управлением lifetime)

  Подписка обработчиков может не удаться на хосте, который её не разрешает. Инициализация при этом
  завершается успешно, контейнер остаётся рабочим, но завершение работы теперь зависит от явного
  вызова `DisposeAsync`. На POSIX-платформе `Ctrl+C` обрабатывается только регистрацией сигнала,
  поэтому одно нажатие запускает одно освобождение.
- `cancellationToken` (по умолчанию `default`): ограничивает ожидание вызывающего и отклоняется сразу,
  если уже отменён, до создания любого провайдера. Он не прерывает работу, которую провайдер уже начал,
  поскольку initializer провайдера не принимает токен.

**Возвращает:** `Task`

Все экземпляры провайдеров создаются по уровням: сначала зависимости, затем зависящие от них компоненты; этот этап завершается до запуска любых методов `InitializeAsync`. Затем initializers провайдеров одного уровня выполняются параллельно. Поддерживаются `Task` и `ValueTask`.

Инициализация за время жизни процесса происходит ровно один раз: синглтон существует столько, сколько существует приложение. Любой повторный вызов выбрасывает `InvalidOperationException` из самого вызова, а не возвращает задачу: отклоняется вызов во время идущей инициализации, после её завершения и после освобождения, причём сообщение различает эти случаи. Сбойная инициализация тоже терминальна — она освобождает все созданные экземпляры в обратном порядке зависимостей, cleanup продолжается после отдельных ошибок disposer-ов, а исходная ошибка инициализации сохраняется. Если очистка тоже завершилась ошибкой, она прикрепляется к пробрасываемому исключению инициализации в `Data` под ключом `SingletonDI.InitializationCleanupFailure` — это единственное место, где её можно увидеть, поэтому приложение, логирующее только `ex.Message`, её не увидит. Регистрация нового провайдера после начала инициализации запрещается.

К моменту завершения `InitializeAsync` [startup-данные](#startup-данные), переданные провайдерам, освобождены: ссылки обнулены, а значения с `IDisposable` или `IAsyncDisposable` освобождены. То же происходит и при сбое. Ошибка освобождения данных при сбойной инициализации прикрепляется к исключению инициализации в `Data` под ключом `SingletonDI.StartupDataCleanupFailure`.

Обычный доступ к сгенерированному свойству или разрешение через скрытый host до успешной инициализации и вне активного контекста инициализации выбрасывает `InvalidOperationException`. После освобождения выбрасывается исключение о том, что контейнер освобождён: освобождение терминально, и это не та же ситуация. В активном контексте инициализации provider factory или конструктор может разрешать уже созданные зависимости; SampleApp использует этот паттерн в конструкторах провайдеров.

**Примеры:**

```csharp
// Стандартное использование с автоматической регистрацией shutdown-обработчиков
await SingletonDIInitializer.InitializeAsync();

// Ручное управление lifetime (без автоматических shutdown-обработчиков)
await SingletonDIInitializer.InitializeAsync(registerShutdownHandlers: false);

// ... работа с приложением ...

// Явный вызов освобождения ресурсов
await SingletonDIInitializer.DisposeAsync();
```

### Startup-данные

```csharp
public static class SingletonDIStartupData
{
    public static void Set<T>(string name, T value);
    public static T Get<T>(string name);
}
```

Некоторым провайдерам нужно значение, которое знает только код, запускающий приложение: секция конфигурации из файла, учётные данные из переменных окружения, строка подключения из аргументов запуска. `SingletonDIStartupData` — необязательный канал передачи такого значения. Это статический класс в `SingletonDI.Generated`, ему не нужны ни атрибуты, ни поддержка генератора, а провайдер читает данные обычным вызовом из конструктора или из `InitializeAsync`.

```csharp
// В любом месте до инициализации, в том числе из кода, выполняющегося до композиционного корня.
SingletonDIStartupData.Set("connection", "Host=db;Database=app");

await SingletonDIInitializer.InitializeAsync();
```

```csharp
[SingletonDIProvide]
public sealed class DatabaseService : IDatabaseService
{
    private readonly string _connection;

    public DatabaseService()
    {
        _connection = SingletonDIStartupData.Get<string>("connection");
    }

    public Task InitializeAsync() => Task.CompletedTask;
}
```

**Контракт:**
- Имя уникально. `Set` на уже занятое имя выбрасывает `InvalidOperationException` независимо от типа прошлого вызова, поэтому одно имя означает ровно один тип.
- `Get<T>` требует тот же аргумент типа, что и `Set<T>`. Базовый или производный тип выбрасывает `InvalidCastException`: имя, означающее «что бы ни спросил читатель», не является контрактом. Имя, которое никогда не устанавливалось, выбрасывает `KeyNotFoundException`.
- `null`-имя выбрасывает `ArgumentNullException`, пустое или пробельное — `ArgumentException`. `null`-значение сохраняется как любое другое, а отсутствующее имя по-прежнему сообщается как отсутствующее.
- Запись запрещается с первого вызова `InitializeAsync`. `Set` после него выбрасывает `InvalidOperationException`, независимо от того, завершилась ли инициализация, — ничто не может присоединиться к уже идущей инициализации.
- Чтение безопасно откуда угодно, пока данные существуют, в том числе из параллельных initializers одного уровня зависимостей.
- Когда `InitializeAsync` завершается — успешно или нет — все значения освобождаются: ссылки обнуляются, каждое значение с `IAsyncDisposable` или `IDisposable` освобождается. Чтение после этого выбрасывает `InvalidOperationException`. Очистка продолжается после отдельной ошибки; одна ошибка освобождения пробрасывается как есть, несколько сообщаются как `AggregateException`.

**Владение:** контейнер всегда освобождает значения, которые держит. Провайдер, которому освобождаемое значение нужно дольше собственной инициализации, обязан скопировать нужное или построить свой ресурс поверх него — иначе контейнер освободит объект, которым провайдер ещё пользуется. Провайдер, которому не передали значение или передали не тот тип, должен позволить исключению уронить приложение, а не продолжить работу со значением по умолчанию: именно это делают здесь `KeyNotFoundException` и `InvalidCastException`.

### DisposeAsync

```csharp
public static ValueTask DisposeAsync(CancellationToken cancellationToken = default)
```

Асинхронно освобождает все инициализированные синглтоны, реализующие `IAsyncDisposable` или `IDisposable`. Метод возвращает `ValueTask`; параллельные и повторные вызовы идемпотентны. Очистка продолжается после ошибки отдельного disposer-а, а ошибка освобождения сообщается после обработки остальных экземпляров. `cancellationToken` ограничивает ожидание незавершённой инициализации, поэтому зависший initializer провайдера не оставит вызывающего ждать вечно. Он не прерывает уже начавшийся disposer, а отменённое таким образом освобождение не выполняется, поэтому контейнер остаётся инициализированным.

**Возвращает:** `ValueTask`

**Порядок освобождения:**
- Уровни графа зависимостей освобождаются в обратном порядке инициализации (LIFO)
- Провайдеры одного уровня освобождаются параллельно
- `DisposeAsync()` используется предпочтительно, если провайдер реализует и `IAsyncDisposable`, и `IDisposable`

**Пример:**

```csharp
public static async Task Main(string[] args)
{
    await SingletonDIInitializer.InitializeAsync();
    
    try
    {
        // Работа приложения
        await RunApplicationAsync();
    }
    finally
    {
        // Явное освобождение ресурсов
        await SingletonDIInitializer.DisposeAsync();
    }
}
```

## Диагностика

Генератор сообщает об ошибках на этапе компиляции, а также одной подсказкой о зависимости, которую потребитель никогда не использует:

| ID | Уровень | Описание |
|---|---|---|
| **DM0001** | Error | Duplicate property name |
| **DM0002** | Error | Cannot use [SingletonDIProvide] on abstract class |
| **DM0003** | Error | Consumer property name conflicts with a generated name in the same dependency set |
| **DM0004** | Error | Missing parameterless constructor |
| **DM0005** | Error | InitializeAsync method has inaccessible access modifier |
| **DM0006** | Error | Referenced type is not a provider |
| **DM0007** | Error | Consumer must be partial |
| **DM0008** | Error | Self-reference not allowed |
| **DM0009** | Error | Circular dependency detected |
| **DM0010** | Error | Duplicate type in SingletonDIConsume attribute arguments |
| **DM0012** | Error | InitializeAsync method cannot be static |
| **DM0013** | Error | Invalid property name |
| **DM0014** | Error | Property name is a reserved keyword |
| **DM0015** | Error | Generic types are not supported for singletons |
| **DM0016** | Error | Invalid `ServiceType` |
| **DM0017** | Error | Executable has an unmapped consumer dependency and requires a composition root |
| **DM0018** | Error | No provider for requested service |
| **DM0019** | Error | Multiple providers for service key |
| **DM0020** | Error | Provider module marker is missing |
| **DM0021** | Error | Provider module bootstrap method is missing |
| **DM0022** | Error | Provider or service type is not accessible from generated code |
| **DM0023** | Error | Generic `InitializeAsync` methods are not supported |
| **DM0024** | Error | Open generic dependencies are not supported |
| **DM0025** | Error | Generated consumer property name already exists |
| **DM0026** | Error | A containing consumer type must be partial |
| **DM0027** | Error | Generated source requires C# 9 or later |
| **DM0028** | Error | File-scoped consumers require C# 10 or later |
| **DM0029** | Error | File-local consumer is not supported |
| **DM0030** | Error | Aliased service type is not supported |
| **DM0031** | Error | Consumer type parameter attributes are not supported |
| **DM0032** | Error | Provider required members are not supported |
| **DM0033** | Error | Nullable initializer return type is not supported |
| **DM0034** | Error | InitializeAsync has an unsupported return type |
| **DM0035** | Error | Provider nested in a generic type is not supported |
| **DM0036** | Suggestion | Unused dependency in SingletonDIConsume |

Идентификаторы сервисов и провайдеров в межпроектной диагностике включают содержащую их сборку. Повторные ссылки на одну сборку дедуплицируются, а одинаковые имена типов из разных сборок остаются разными CLR-типами. `DM0019` также выдаётся для конфликтов локальных `ServiceType`-сопоставлений, не только в composition root, и сообщает все конфликтующие identity провайдеров. Диагностика также сообщает о неоднозначности, когда одно полное имя связано с несколькими identity, например локальный `App.Service` и подключённый `App.Service`; assembly identity сохраняются.

### Где выводится диагностика

Каждая диагностика привязана к самому маленькому фрагменту исходника, который читателю нужно изменить, поэтому ошибка никогда не подчёркивает класс целиком. Проблема провайдера указывает на токен, который объявляет провайдера или порочный член: модификатор `abstract` или `static` для `DM0002`, конструктор для `DM0004`, список типовых параметров для `DM0015`, обязательный член для `DM0032`, внешний generic-тип для `DM0035` и имя провайдера для `DM0022`. Проблема с именем свойства указывает на аргумент, в котором записано это имя (`DM0001`, `DM0003`), а отсутствующий провайдер - на аргумент, который его запрашивает (`DM0017`, `DM0018`). Цикл привязывается к провайдеру, с которого начинается описанный цикл (`DM0009`), а потребитель с file-scoped namespace - к имени пространства имён (`DM0028`).

Единственные диагностики без исходного расположения - `DM0020` и `DM0021`: они описывают подключённую сборку, в которой нет объявления в собираемом проекте.

### Code fixes

Анализатор поставляет исправление кода для `DM0004`, `DM0005`, `DM0007`, `DM0010`, `DM0012` и `DM0036`, а также рефакторинг, добавляющий провайдеру инициализатор `InitializeAsync`. Каждое из них изменяет только тот текст, за который отвечает. Применение правки никогда не переформатирует окружающий код: пробелы внутри сигнатур и тел методов, приведения типов, списков параметров и аргументов атрибутов сохраняются в точности такими, какими были написаны, а документ, отформатированный по правилам стиля проекта, после применения правки остаётся неизменным.

Единственная область, которую правка вправе переразметить, - это её собственная: список модификаторов, в который она пишет, и пробелы, отделяющие добавляемый член от члена над ним.

Любую правку можно применить сразу ко всем вхождениям в текущем файле, и это весь объём поддержки массового исправления. Запуск шире файла не предлагается, потому что работать он не может: IDE запрашивает у анализатора диагностики для исправления по документам, отвечает по компиляции, а эти диагностики сообщает генератор исходного кода, а не компиляция, поэтому запуск не находит ничего, сообщает об успехе и не меняет исходный код. Поэтому IDE предлагает только ту правку, которая работает, а не ту, что молча ничего не делает.

### DM0001: Duplicate property name

Возникает, когда несколько атрибутов `[SingletonDIProvide]`, которые могут попасть в один dependency set consumer, указывают одинаковое значение `propertyName`. Composition root ограничивает проверку провайдерами, реально используемыми consumer-ами; несвязанные провайдеры не блокируют корректный root.

```csharp
[SingletonDIProvide(propertyName: "DbService")]
public class DatabaseService { }

[SingletonDIProvide(propertyName: "DbService")]  // DM0001
public class AnotherDatabaseService { }
```

### DM0002: Cannot use [SingletonDIProvide] on abstract class

Возникает, когда атрибут `[SingletonDIProvide]` применяется к абстрактному классу. Синглтон должен быть конкретным классом, который можно инстанцировать.

```csharp
[SingletonDIProvide]  // DM0002
public abstract class BaseService { }
```

### DM0003: Конфликт имени свойства consumer

Возникает, когда две зависимости одного consumer получают одинаковое имя свойства, включая custom `PropertyName` провайдера и имя contract-зависимости. Диагностика содержит конфликтующее свойство и identity сервиса; генератор применяет namespace-qualified fallback ко второму свойству и сообщает о конфликте, не создавая неоднозначный API.

```csharp
[SingletonDIProvide("IServiceInstance")]
public class Service : IService { }

[SingletonDIConsume(typeof(Service), typeof(IService))]
public partial class Consumer { } // DM0003; contract-зависимость получает fallback-имя
```

### DM0004: Missing parameterless constructor

Возникает, когда класс с `[SingletonDIProvide]` не имеет публичного конструктора без параметров. Генератор требует возможность создать экземпляр через `new()`.

```csharp
[SingletonDIProvide]  // DM0004
public class DatabaseService
{
    // Нет конструктора без параметров, только с параметрами
    public DatabaseService(string connectionString) { }
}
```

### DM0005: InitializeAsync method has inaccessible access modifier

Возникает, когда метод `InitializeAsync` объявлен с недоступным модификатором доступа. Метод должен быть `public`, `internal` или `protected internal`.

```csharp
[SingletonDIProvide]
public class DataService
{
    private Task InitializeAsync() { return Task.CompletedTask; }  // DM0005
}
```

### DM0006: Referenced type is not a provider

Возникает, когда `[SingletonDIConsume]` ссылается на неподдерживаемый тип. Concrete class без `[SingletonDIProvide]` недопустим; interface или abstract class может быть внешним контрактом, реализацию которого проверит composition root.

```csharp
// Класс без атрибута [SingletonDIProvide]
public class SomeService { }

[SingletonDIConsume(typeof(SomeService))]  // DM0006
public partial class Consumer { }
```

### DM0007: Consumer must be partial

Возникает, когда класс с `[SingletonDIConsume]` не объявлен как `partial`. Генератор требует `partial` для добавления свойств.

```csharp
[SingletonDIConsume(typeof(DatabaseService))]  // DM0007
public class OrderController  // Отсутствует ключевое слово partial
{
}
```

### DM0008: Self-reference not allowed

Возникает, когда класс указывает сам себя в `[SingletonDIConsume]`. Это приведёт к бесконечной рекурсии.

```csharp
[SingletonDIProvide]
[SingletonDIConsume(typeof(SelfReferencingService))]  // DM0008
public class SelfReferencingService { }
```

### DM0009: Circular dependency detected

Возникает, когда обнаружена циклическая зависимость между провайдерами. Циклы приводят к невозможности корректной инициализации.

```csharp
[SingletonDIProvide]
[SingletonDIConsume(typeof(ServiceB))]  // DM0009: A зависит от B
public partial class ServiceA { }

[SingletonDIProvide]
[SingletonDIConsume(typeof(ServiceA))]  // DM0009: B зависит от A
public partial class ServiceB { }
```

### DM0010: Duplicate type in SingletonDIConsume attribute arguments

Возникает, когда один и тот же тип указан несколько раз в `[SingletonDIConsume]`.

```csharp
[SingletonDIConsume(typeof(DatabaseService), typeof(DatabaseService))]  // DM0010
public partial class OrderController { }

[SingletonDIConsume(typeof(DatabaseService))]
[SingletonDIConsume(typeof(DatabaseService))]  // DM0010 на втором вхождении
public partial class OrderController { }
```

### DM0012: InitializeAsync method cannot be static

Возникает, когда метод `InitializeAsync` объявлен как `static`. Метод инициализации должен быть экземплярным.

```csharp
[SingletonDIProvide]
public class DataService
{
    public static Task InitializeAsync() { return Task.CompletedTask; }  // DM0012
}
```

### DM0013: Invalid property name

Возникает, когда имя свойства в `[SingletonDIProvide]` содержит недопустимые символы. Имя должно начинаться с буквы или подчёркивания и содержать только буквы, цифры или подчёркивания.

```csharp
[SingletonDIProvide("invalid-name")]  // DM0013: дефис недопустим
public class DatabaseService { }
```

### DM0014: Property name is a reserved keyword

Возникает, когда имя свойства в `[SingletonDIProvide]` является зарезервированным ключевым словом C#.

```csharp
[SingletonDIProvide("class")]  // DM0014: зарезервированное слово
public class DatabaseService { }
```

### DM0015: Generic types are not supported for singletons

Возникает, когда атрибут `[SingletonDIProvide]` применяется к generic типу. SingletonDI не поддерживает generic типы как синглтоны, так как для каждого generic-параметра потребовался бы отдельный экземпляр. Провайдер, у которого нет собственных параметров типа, но вложенный в generic тип, сообщается диагностикой DM0035, потому что причина выше к нему не относится.

```csharp
[SingletonDIProvide]  // Error DM0015
public class Repository<T>
{
}
```

### DM0016: Invalid ServiceType

Возникает, когда `ServiceType` не является reference type, которому назначается провайдер. Один провайдер может объявить только один `ServiceType`.

```csharp
public interface ICacheService { }

[SingletonDIProvide(ServiceType = typeof(ICacheService))]  // DM0016
public sealed class DatabaseService { }
```

### DM0017: Исполняемый проект имеет несопоставленную зависимость consumer

Возникает, когда исполняемый проект без `SingletonDICompositionRoot=true` содержит зависимость consumer, которая не сопоставлена локальной картой провайдеров. Это включает interface/abstract-контракт, объявленный в текущей сборке, контракт из другой сборки и concrete provider из другой сборки. Библиотеки-потребители не получают `DM0017`; их зависимости проверяет исполняемый composition root.

### DM0018: No provider for requested service

Возникает, когда для любой зависимости в полном графе composition root отсутствует провайдер в service map. Это включает зависимости локальных и внешних провайдеров, зависимости подключённых потребителей и зависимости потребителей самого root-проекта. В сообщении каждый отсутствующий сервис указывается с assembly-qualified identity. Провайдер, который был объявлен, но отклонён при генерации, здесь не сообщается: его собственная диагностика уже объясняет отклонение, а сообщение об отсутствующем провайдере назвало бы провайдера, который автор написал.

### DM0019: Multiple providers for service key

Возникает, когда несколько провайдеров отображаются на один concrete или contract service key. Диагностика также сообщает о неоднозначности, когда одно полное имя источника связано с несколькими service/provider identity, включая одинаковое имя `App.Service` в root и подключённой provider-сборке. Такие identity не объединяются по полному имени; их assembly identity сохраняются в диагностике. Конфликт между локальным провайдером и провайдером из подключённой сборки сообщается независимо от того, является ли проект composition root.

### DM0020: Provider module marker is missing

Возникает, когда подключённая публичная provider-сборка не содержит сгенерированный assembly marker `SingletonDIProviderModuleAttribute`. Provider-пакет или проект должен быть собран совместимыми generator/runtime-протоколом SingletonDI до того, как composition root сможет его загрузить.

### DM0021: Provider module bootstrap is missing

Возникает, когда помеченная provider-сборка не предоставляет публичный статический параметрический метод `Bootstrap()`. Пересоберите провайдера совместимым генератором SingletonDI.

### DM0022: Provider type is not accessible

Возникает, когда сгенерированный код не может именовать провайдера, контракт сервиса, зависимость провайдера или зависимость consumer-а из-за объявленной доступности или file-local содержащего типа. Используйте публичный тип либо тип, доступный сборке. Зависимость consumer-а отклоняется по той же причине даже тогда, когда файл с атрибутом её разрешает: сгенерированное свойство находится в отдельном документе. Доступность проверяется относительно сборки, в которую попадает сгенерированный код, а для провайдера это его собственная сборка, поэтому провайдер из подключённой сборки может использовать свой internal-контракт или internal-зависимость.

### DM0023: Generic InitializeAsync is not supported

Возникает, когда параметрический метод `InitializeAsync` объявляет собственные параметры типа. Уберите параметры типа у метода или выразите инициализацию через не-generic метод.

### DM0024: Open generic dependency is not supported

Возникает, когда провайдер или consumer использует несобранный generic-тип, например `typeof(IContract<>)`. Используйте конкретизированный тип зависимости.

### DM0025: Consumer property name already exists

Возникает, когда генерируемое свойство зависимости конфликтует с членом, уже объявленным в consumer или унаследованным от базового типа. Переименуйте свойство зависимости или удалите конфликтующий член; генератор пропустит конфликтующее свойство.

Проверка охватывает больше, чем сказано выше: DM0025 срабатывает и на член с тем же именем на реализуемом интерфейсе, хотя класс не наследует члены у интерфейсов, и совпадение идёт только по имени, поэтому срабатывание вызывают также поле, метод или вложенный тип с таким именем. DM0025 срабатывает и на параметр типа самого consumer-а или содержащего его типа: параметр типа видим во всём теле типа и при этом не является членом.

### DM0026: Consumer containing type is not partial

Возникает, когда вложенный consumer имеет содержащий тип, который нельзя переоткрыть. Объявите все содержащие типы как `partial`.

### DM0027: Generated code requires C# 9 or newer

Возникает, когда версия языка компиляции ниже C# 9. Повысьте версию языка проекта или используйте совместимый target framework.

### DM0028: File-scoped consumers require C# 10

Возникает, когда consumer в file-scoped namespace компилируется с версией языка ниже C# 10. Повысьте версию языка или используйте блочный namespace.

### DM0029: File-local consumer is not supported

Возникает, когда consumer объявлен с модификатором доступа `file`. Сгенерированный код не может переоткрыть file-local тип, поэтому consumer partial не создаётся. Объявите consumer с доступностью `internal` или `public`.

### DM0030: Aliased service type is not supported

Возникает, когда `ServiceType` провайдера или зависимость consumer указывает тип через `extern alias`. Сгенерированный код не может воспроизвести alias, потому что подключённая provider-сборка не содержит объявлений alias из проекта consumer. Укажите тип по его глобальному имени.

### DM0031: Consumer type parameter attributes are not supported

Возникает, когда consumer объявляет атрибуты на своих параметрах типа. Сгенерированный код переоткрывает объявление consumer без этих целей атрибутов, что привело бы к ошибке компилятора. Перенесите атрибут на использование параметра типа или удалите его.

### DM0032: Provider required members are not supported

Возникает, когда у провайдера есть required-члены, а его публичный параметрический конструктор не объявляет `[SetsRequiredMembers]`. Сгенерированное создание объекта не может удовлетворить эти члены. Пометьте конструктор `[SetsRequiredMembers]` или уберите `required` у членов провайдера.

### DM0033: Nullable initializer return type is not supported

Возникает, когда метод `InitializeAsync` провайдера возвращает `Task?` или `ValueTask?`. Генерируемая регистрация требует non-nullable task, поскольку `null` нарушил бы порядок инициализации. Возвращайте non-nullable `Task` или `ValueTask`.

### DM0034: InitializeAsync has an unsupported return type

Возникает, когда провайдер объявляет `InitializeAsync` без параметров, тип возврата которого — не `Task` и не `ValueTask`, например `async void` или `Task<int>`. Метод не регистрируется как инициализатор. Возвращайте non-generic `Task` или `ValueTask`.

### DM0035: Provider nested in a generic type is not supported

Возникает, когда провайдер, не имеющий собственных параметров типа, объявлен внутри generic типа. Генерируемый код не может назвать такого провайдера, потому что единственное его полностью квалифицированное имя не является допустимым исходником C#. Объявляйте провайдера в не-обобщённом типе.

### DM0036: Unused dependency in SingletonDIConsume

Единственная диагностика, которая не является ошибкой. Она подчёркивает тип в атрибуте `[SingletonDIConsume]`, который потребитель нигде не читает, а её исправление кода удаляет этот тип из атрибута. Зависимость, которую никто не читает, - это лишний тип в атрибуте и лишний экземпляр, создаваемый при старте, но программу она не ломает, поэтому IDE сообщает о ней как о подсказке.

Зависимость считается используемой, если любая часть потребителя называет либо сгенерированное свойство, которое её разрешает, либо сам объявленный тип, потому что провайдер - обычный класс, чьи статические члены доступны напрямую:

```csharp
[SingletonDIConsume(typeof(ProgramPaths), typeof(DetectPeopleService))]
public static partial class CropAllImgsInPreset
{
    public void Test()
    {
        DetectPeopleService.Start(); // DetectPeopleService используется
    }
}                                     // ProgramPaths сообщается здесь
```

Проверка охватывает все `partial`-части потребителя, вложенные в него типы и каждый тип той же сборки, который от него наследуется, потому что атрибут наследуется и производное объявление читает те же сгенерированные свойства. Производный тип из другой сборки анализатору не виден, и использование через `global using`-псевдоним тоже не распознаётся; подавите диагностику для зависимости, объявленной намеренно, либо точечно через `#pragma warning disable DM0036`, либо для всего проекта через `dotnet_diagnostic.DM0036.severity = none` в `.editorconfig`.

Удаление последнего типа из атрибута удаляет и сам атрибут, а тип, у которого не осталось ни одного consume-атрибута, перестаёт быть потребителем.

## Ограничения

- **Только синглтоны** — библиотека не поддерживает Scoped или Transient lifestyles
- **Один контракт на провайдера** — провайдер может объявить не более одного `ServiceType`; несколько contract types для одной реализации не поддерживаются
- **Один процессный root** — runtime-реестр общий для всего процесса; независимые composition roots в одном процессе не поддерживаются
- **Только публичные внешние провайдеры** — composition root импортирует публичные `[SingletonDIProvide]`-типы из подключённых сборок
- **Общий контракт для обратных зависимостей** — библиотека, использующая реализацию из приложения, должна зависеть от нижнеуровневой Contracts-сборки, а не от приложения
- **`struct` запрещён** — только `class` может быть провайдером

## Лицензия

MIT License
