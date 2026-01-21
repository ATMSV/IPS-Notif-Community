# IPS-Plan: Руководство по разработке модулей IPS PLM

> Этот файл содержит накопленный опыт работы с IPS PLM и лучшие практики для создания новых модулей расширения.

## Сборка проекта

### Требования
- Visual Studio 2019/2022 с поддержкой .NET Framework 4.8
- Или MSBuild из Visual Studio Build Tools

### ВАЖНО: Используйте MSBuild, а не dotnet build!
```batch
# Правильно (через Visual Studio или MSBuild):
msbuild IPS-Notif.csproj /p:Configuration=Release

# Или открыть в Visual Studio и нажать Build

# НЕПРАВИЛЬНО - не поддерживает старый формат csproj с WPF:
dotnet build  # НЕ РАБОТАЕТ!
```

**Почему?** Проект использует старый формат .csproj (не SDK-style), который требуется для корректной интеграции с IPS PLM. Команда `dotnet build` не полностью поддерживает такие проекты, особенно с XAML.

### Установка
1. Скомпилировать проект (Release)
2. Скопировать `bin\Release\IPS-Notif.dll` в папку Extensions IPS PLM
3. Перезапустить IPS PLM Client

## Содержание
1. [Архитектура проекта](#архитектура-проекта)
2. [Работа с IPS PLM API](#работа-с-ips-plm-api)
3. [Паттерны и структура кода](#паттерны-и-структура-кода)
4. [Типичные грабли и их решения](#типичные-грабли-и-их-решения)
5. [Работа с объектами и связями](#работа-с-объектами-и-связями)
6. [UI интеграция](#ui-интеграция)
7. [Серверные обработчики](#серверные-обработчики)
8. [Чеклист для нового модуля](#чеклист-для-нового-модуля)

---

## Архитектура проекта

### Структура папок
```
МойМодуль/
├── Constants/           # GUID типов, атрибутов, константы
├── Entities/            # Модели данных (с INotifyPropertyChanged)
├── Data/                # Repository, SessionProvider, MetaData
├── Services/            # Бизнес-логика
├── UI/Wpf/              # XAML и code-behind
├── МойМодуль.Server/    # Серверная часть (обработчики событий)
└── МойМодуль.csproj     # Проект (.NET Framework 4.8)
```

### Два типа сборок
- **Клиентская DLL** - загружается в IPS Client, содержит UI и логику
- **Серверная DLL** - загружается на сервер IPS, обрабатывает события БД

---

## Работа с IPS PLM API

### SessionKeeper - КРИТИЧЕСКИ ВАЖНО!

**Главное правило**: ВСЕ операции с IPS PLM выполняются через `SessionKeeper`:

```csharp
// ✅ ПРАВИЛЬНО
using (SessionKeeper keeper = new SessionKeeper())
{
    IUserSession session = keeper.Session;  // Используйте .Session, НЕ .UserSession!
    IDBObject obj = session.GetObject(objectId);
    // ... работа с объектом
}  // Автоматически очищается

// ❌ НЕПРАВИЛЬНО - утечка ресурсов!
IUserSession session = new SessionKeeper().UserSession;

// ❌ НЕПРАВИЛЬНО - неправильное свойство
using (var keeper = new SessionKeeper())
{
    var session = keeper.UserSession;  // НЕПРАВИЛЬНО! Используйте .Session
}
```

### Получение объекта по ID
```csharp
using (SessionKeeper keeper = new SessionKeeper())
{
    IDBObject obj = keeper.Session.GetObject(objectId);
    if (obj != null)
    {
        string designation = obj.GetAttributeByGuid(
            new Guid(DESIGNATION_ATTR_GUID))?.AsString;
    }
}
```

### Получение коллекции объектов по типу
```csharp
using (SessionKeeper keeper = new SessionKeeper())
{
    long typeId = MetaDataHelper.GetObjectTypeID(keeper.Session, new Guid(TYPE_GUID));
    IDBObjectCollection objects = keeper.Session.GetObjectCollection(typeId);

    foreach (IDBObject obj in objects)
    {
        // обработка
    }
}
```

### SQL-подобные запросы через DBRecordSetParams
```csharp
// Условия фильтрации
var conditions = new ConditionStructure[]
{
    new ConditionStructure(
        (int)attributeId,           // ID атрибута
        (RelationalOperators)1,     // Оператор (см. ниже)
        null,                       // Значение для сравнения
        (LogicalOperators)0,        // Логический оператор (AND/OR)
        0,                          // Группировка
        false)                      // Инвертировать
};

// Колонки для выборки (ID атрибутов)
int[] columns = new int[] { (int)attr1Id, (int)attr2Id };

var queryParams = new DBRecordSetParams(conditions, columns, 0, int.MaxValue);
DataTable results = objectCollection.Select(queryParams);

foreach (DataRow row in results.Rows)
{
    long objId = (long)row["F_OBJECT_ID"];
    string value = row[0]?.ToString();
}
```

### RelationalOperators (операторы сравнения)
| Значение | Константа | Описание |
|----------|-----------|----------|
| 0 | Empty | Атрибут пустой |
| 1 | NotEmpty | Атрибут не пустой |
| 2 | Equals | Равно |
| 3 | NotEquals | Не равно |
| 4 | Greater | Больше |
| 5 | GreaterOrEquals | Больше или равно |
| 6 | Less | Меньше |
| 7 | LessOrEquals | Меньше или равно |
| 8 | Substring | Содержит подстроку |
| 32 | StringTemplate | Паттерн (??-????* = две буквы, тире, 4 цифры) |

### Работа с атрибутами объекта
```csharp
// Чтение атрибута
IDBAttribute attr = obj.GetAttributeByGuid(new Guid(ATTR_GUID));
string stringValue = attr?.AsString;
DateTime? dateValue = attr?.AsDateTime;
int? intValue = attr?.AsInteger;

// Запись атрибута (объект должен быть заблокирован)
obj.CheckOut(false);  // false = не создавать версию
IDBAttribute attr = obj.GetAttributeByGuid(new Guid(ATTR_GUID));
attr.Value = newValue;
obj.CommitCreation("Комментарий к изменению");
```

### Работа со связями
```csharp
// Получение связанных объектов (дочерних)
long relationTypeId = MetaDataHelper.GetRelationTypeID(
    keeper.Session, new Guid(RELATION_GUID));

IDBRelationCollection relations = obj.GetRelationCollection(relationTypeId);
relations.GoToFirstRow();

while (!relations.IsEOF)
{
    long childId = relations.ChildObjectID;
    IDBObject childObj = keeper.Session.GetObject(childId);
    // обработка
    relations.GoToNextRow();
}

// Получение родительских объектов
IDBRelationCollection parentRelations = obj.GetRelationCollection(
    relationTypeId,
    -1);  // -1 = обратное направление (родители)
```

---

## Паттерны и структура кода

### Entry Point модуля (клиент)
```csharp
[Guid("ВАААШ-GUID-МОДУЛЯ")]
public class МойМодуль : IPackage
{
    private IServiceProvider _serviceProvider;

    public void Load(IServiceProvider serviceProvider)
    {
        _serviceProvider = serviceProvider;

        // Инициализация сервисов
        ServiceProviderManager.Initialize(serviceProvider);

        // Регистрация меню
        RegisterMenuItem();

        // Регистрация callback для восстановления окон
        RegisterContentCallback();
    }

    public void Unload()
    {
        // Очистка ресурсов
    }

    private void RegisterMenuItem()
    {
        var barManager = _serviceProvider.GetService(typeof(BarManager)) as BarManager;
        if (barManager == null) return;

        // Найти меню "Модули"
        BarSubItem modulesMenu = barManager.Items
            .OfType<BarSubItem>()
            .FirstOrDefault(x => x.Content?.ToString() == "Модули");

        if (modulesMenu != null)
        {
            var menuItem = new BarButtonItem
            {
                Content = "Мой модуль",
                Glyph = IconHelper.GetIcon("module_icon")
            };
            menuItem.ItemClick += ShowMyPanel_Click;
            modulesMenu.Items.Add(menuItem);
        }
    }

    private void RegisterContentCallback()
    {
        var contentProvider = _serviceProvider.GetService(typeof(IContentProvider))
            as IContentProvider;
        contentProvider?.RegisterContentCallback("МойМодульPanel", CreatePanel);
    }

    private FrameworkElement CreatePanel()
    {
        return new МойМодульPanel();
    }
}
```

### ServiceProviderManager (простой DI)
```csharp
public static class ServiceProviderManager
{
    public static IServiceProvider ServiceProvider { get; private set; }
    public static МойСервис МойСервис { get; set; }

    public static void Initialize(IServiceProvider serviceProvider)
    {
        ServiceProvider = serviceProvider;
        МойСервис = new МойСервис();
    }
}
```

### Модель данных с INotifyPropertyChanged
```csharp
public class МойЭлемент : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler PropertyChanged;

    private string _название;
    public string Название
    {
        get => _название;
        set
        {
            if (_название != value)
            {
                _название = value;
                OnPropertyChanged(nameof(Название));
            }
        }
    }

    // Для иерархии
    public МойЭлемент Parent { get; set; }
    public ObservableCollection<МойЭлемент> Children { get; set; }
    public int Level { get; set; }
    public bool IsExpanded { get; set; }
    public bool HasChildren => Children?.Count > 0;

    protected void OnPropertyChanged(string propertyName)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
```

### Repository Pattern
```csharp
public class МойRepository
{
    public List<МойЭлемент> GetAll()
    {
        var result = new List<МойЭлемент>();

        using (SessionKeeper keeper = new SessionKeeper())
        {
            long typeId = MetaDataHelper.GetObjectTypeID(
                keeper.Session, new Guid(TYPE_GUID));
            IDBObjectCollection objects = keeper.Session.GetObjectCollection(typeId);

            foreach (IDBObject obj in objects)
            {
                result.Add(MapToEntity(obj));
            }
        }

        return result;
    }

    public bool Update(МойЭлемент item)
    {
        try
        {
            using (SessionKeeper keeper = new SessionKeeper())
            {
                IDBObject obj = keeper.Session.GetObject(item.ObjectId);
                obj.CheckOut(false);

                SetAttribute(obj, ATTR_GUID, item.Название);

                obj.CommitCreation("Обновление через модуль");
                return true;
            }
        }
        catch (Exception ex)
        {
            DebugLogger.LogError("[МойRepository] Ошибка обновления", ex);
            return false;
        }
    }

    private void SetAttribute(IDBObject obj, string attrGuid, object value)
    {
        if (value == null) return;
        IDBAttribute attr = obj.GetAttributeByGuid(new Guid(attrGuid));
        if (attr != null)
        {
            attr.Value = value;
        }
    }
}
```

---

## Типичные грабли и их решения

### 1. SessionKeeper.UserSession vs SessionKeeper.Session
**Проблема**: Используется `.UserSession` вместо `.Session`
**Решение**: Всегда используйте `keeper.Session`

### 2. Утечка SessionKeeper
**Проблема**: SessionKeeper создается без `using`
**Решение**: Всегда оборачивайте в `using` блок

### 3. Объект не заблокирован при записи
**Проблема**: Попытка изменить атрибут без CheckOut
**Решение**:
```csharp
obj.CheckOut(false);  // Заблокировать
// изменения
obj.CommitCreation("Комментарий");  // Сохранить и разблокировать
```

### 4. GUID атрибута не найден
**Проблема**: Неправильный GUID или атрибут удален
**Решение**:
- Проверьте GUID в IPS Administrator
- Используйте `MetaDataHelper.GetAttributeID()` для проверки

### 5. DataGrid не обновляется при изменении данных
**Проблема**: Модель не реализует INotifyPropertyChanged
**Решение**: Добавьте OnPropertyChanged в setter каждого свойства

### 6. Окно не восстанавливается после перезапуска IPS
**Проблема**: Не зарегистрирован ContentCallback
**Решение**: Вызовите `RegisterContentCallback()` в Load()

### 7. Polling перезаписывает данные пользователя
**Проблема**: При обновлении данных затираются несохраненные изменения
**Решение**:
- Не обновляйте поля, которые пользователь редактирует
- Используйте флаги `IsDirty` для отслеживания изменений

### 8. Медленная загрузка большого количества объектов
**Проблема**: Загрузка по одному объекту через GetObject()
**Решение**: Используйте `DBRecordSetParams` для массовой выборки

### 9. Версии объектов (VersionId)
**Проблема**: Атрибуты заполняются для всех версий
**Решение**: Проверяйте `obj.VersionID == 0` для базовой версии:
```csharp
if (obj.VersionID == 0)  // Только базовая версия
{
    // заполнение атрибутов
}
```

### 10. Предварительные объекты (суффикс "пр")
**Проблема**: Предварительные объекты обрабатываются как финальные
**Решение**: Проверяйте суффикс:
```csharp
bool isPreliminary = designation?.EndsWith(" пр")
                  || designation?.EndsWith("пр")
                  ?? false;
```

### 11. IPackage находится не там, где ожидается
**Проблема**: Интерфейс IPackage не найден в `Intermech.Extensions.Interfaces`
**Решение**: Используйте `Intermech.Interfaces.Plugins`:
```csharp
using Intermech.Interfaces.Plugins;  // НЕ Intermech.Extensions.Interfaces!

[Guid("ВАААШ-GUID")]
public class МойМодуль : IPackage
{
    public string Name => "МойМодуль";  // Обязательное свойство!
    public void Load(IServiceProvider sp) { }
    public void Unload() { }
}
```

### 12. IContentProvider находится в Intermech.Docking
**Проблема**: `IContentProvider` не найден
**Решение**: Добавьте ссылку на `Intermech.Docking.dll` и используйте:
```csharp
using Intermech.Docking;

var contentProvider = serviceProvider.GetService(typeof(IContentProvider)) as IContentProvider;
contentProvider?.RegisterContentCallback("PanelId", () => new МояПанель());
contentProvider?.ShowContent("PanelId", "Название панели");
```

### 13. MetaDataHelper.GetObjectTypeID - неправильная сигнатура
**Проблема**: Метод принимает один аргумент (Guid), а не два (session, Guid)
**Решение**:
```csharp
// ✅ ПРАВИЛЬНО (версия 7.0.4.1853)
int typeId = MetaDataHelper.GetObjectTypeID(new Guid(TYPE_GUID));

// ❌ НЕПРАВИЛЬНО
long typeId = MetaDataHelper.GetObjectTypeID(session, new Guid(TYPE_GUID));
```

### 14. NotificationEventArgs не имеет ObjectIds
**Проблема**: `NotificationEventArgs.ObjectIds` не существует
**Решение**: Используйте доступные свойства:
```csharp
private void OnObjectsCreated(object sender, NotificationEventArgs args)
{
    // Доступные свойства:
    string eventName = args.EventName;
    int itemsCount = args.ItemsCount;
    // ObjectIds НЕТ в этой версии API!
}
```

---

## Работа с объектами и связями

### Основные типы объектов IPS PLM
```csharp
// Стандартные типы
ASSEMBLY_TYPE_GUID      = "cad00132-306c-11d8-b4e9-00304f19f545"  // Сборочная единица
SPECIFICATION_TYPE_GUID = "cad00133-306c-11d8-b4e9-00304f19f545"  // Спецификация
SIGNATURE_TYPE_GUID     = "cad00137-306c-11d8-b4e9-00304f19f545"  // Подпись
DOCUMENT_TYPE_GUID      = "cad00130-306c-11d8-b4e9-00304f19f545"  // Документ
```

### Стандартные связи
```csharp
PRODUCT_STRUCTURE_RELATION  // Состав изделия (родитель → дети)
DOCUMENTATION_RELATION      // Документация (изделие → документ)
SIGNATURE_RELATION          // Подпись (документ → подпись)
```

### Стандартные атрибуты
```csharp
DESIGNATION_ATTR = "cad00020-306c-11d8-b4e9-00304f19f545"  // Обозначение
NAME_ATTR        = "cad00141-306c-11d8-b4e9-00304f19f545"  // Наименование
```

### Получение ID типа/атрибута/связи
```csharp
using (SessionKeeper keeper = new SessionKeeper())
{
    // ID типа объекта
    long typeId = MetaDataHelper.GetObjectTypeID(
        keeper.Session, new Guid(TYPE_GUID));

    // ID атрибута
    long attrId = MetaDataHelper.GetAttributeID(
        keeper.Session, new Guid(ATTR_GUID));

    // ID типа связи
    long relationId = MetaDataHelper.GetRelationTypeID(
        keeper.Session, new Guid(RELATION_GUID));
}
```

### Кэширование метаданных
```csharp
public class MetaDataService
{
    private static readonly object _lock = new object();
    private static MetaDataService _instance;
    public static MetaDataService Instance
    {
        get
        {
            if (_instance == null)
            {
                lock (_lock)
                {
                    if (_instance == null)
                        _instance = new MetaDataService();
                }
            }
            return _instance;
        }
    }

    private long? _myTypeId;
    public long MyTypeId
    {
        get
        {
            if (!_myTypeId.HasValue)
            {
                using (SessionKeeper keeper = new SessionKeeper())
                {
                    _myTypeId = MetaDataHelper.GetObjectTypeID(
                        keeper.Session, new Guid(MY_TYPE_GUID));
                }
            }
            return _myTypeId.Value;
        }
    }
}
```

---

## UI интеграция

### Главная панель (наследование от AppDockControl)
```csharp
public partial class МояПанель : AppDockControl
{
    public МояПанель()
    {
        InitializeComponent();
        Caption = "Моя панель";  // Заголовок вкладки
        DataContext = this;
    }
}
```

### XAML для DataGrid с иерархией
```xml
<DataGrid ItemsSource="{Binding Items}"
          AutoGenerateColumns="False"
          CanUserAddRows="False">
    <DataGrid.Columns>
        <!-- Колонка с деревом -->
        <DataGridTemplateColumn Header="Название" Width="300">
            <DataGridTemplateColumn.CellTemplate>
                <DataTemplate>
                    <StackPanel Orientation="Horizontal">
                        <!-- Отступ по уровню -->
                        <Rectangle Width="{Binding Level,
                            Converter={StaticResource LevelToIndentConverter}}"/>

                        <!-- Кнопка развернуть/свернуть -->
                        <ToggleButton IsChecked="{Binding IsExpanded}"
                                      Visibility="{Binding HasChildren,
                                          Converter={StaticResource BoolToVisibility}}">
                            <TextBlock Text="{Binding IsExpanded,
                                Converter={StaticResource ExpandIconConverter}}"/>
                        </ToggleButton>

                        <TextBlock Text="{Binding Название}" Margin="5,0,0,0"/>
                    </StackPanel>
                </DataTemplate>
            </DataGridTemplateColumn.CellTemplate>
        </DataGridTemplateColumn>

        <!-- Обычные колонки -->
        <DataGridTextColumn Header="Статус" Binding="{Binding Статус}"/>
        <DataGridTextColumn Header="Дата"
                            Binding="{Binding Дата, StringFormat=dd.MM.yyyy}"/>
    </DataGrid.Columns>
</DataGrid>
```

### Конвертеры для дерева
```csharp
public class LevelToIndentConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        int level = (int)value;
        return level * 20;  // 20 пикселей на уровень
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}

public class BoolToExpandIconConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool isExpanded = (bool)value;
        return isExpanded ? "▼" : "▶";
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}
```

---

## Серверные обработчики

### Entry Point сервера
```csharp
[Guid("ВАААШ-СЕРВЕРНЫЙ-GUID")]
public class МойСерверныйПакет : IPackage
{
    public void Load(IServiceProvider serviceProvider)
    {
        // Регистрация обработчиков событий
        var eventService = serviceProvider.GetService(typeof(IEventService))
            as IEventService;

        if (eventService != null)
        {
            // При создании связи
            eventService.RegisterHandler(
                EventType.RelationCreated,
                new RelationCreatedHandler());

            // При изменении объекта
            eventService.RegisterHandler(
                EventType.ObjectChanged,
                new ObjectChangedHandler());
        }
    }

    public void Unload() { }
}
```

### Обработчик события
```csharp
public class ObjectChangedHandler : IEventHandler
{
    public void Handle(IEventContext context)
    {
        try
        {
            IDBObject obj = context.Object;

            // Проверка типа объекта
            if (obj.ObjectType != targetTypeId)
                return;

            // Бизнес-логика
            ProcessObject(obj, context.Session);
        }
        catch (Exception ex)
        {
            LoggingHelper.LogError("Ошибка обработчика", ex);
        }
    }
}
```

---

## Чеклист для нового модуля

### Начальная настройка
- [ ] Создать проект .NET Framework 4.8 (Library)
- [ ] Добавить ссылки на DLL из папки Client IPS PLM
- [ ] Создать структуру папок (Constants, Entities, Data, Services, UI)
- [ ] Создать Entry Point класс с IPackage
- [ ] Сгенерировать уникальный GUID для модуля

### Constants
- [ ] Создать файл TypeAndAttributeGuids.cs
- [ ] Добавить GUID всех используемых типов
- [ ] Добавить GUID всех используемых атрибутов
- [ ] Добавить GUID всех используемых связей

### Data Layer
- [ ] Создать MetaDataService (singleton с кэшированием)
- [ ] Создать Repository с CRUD операциями
- [ ] Использовать SessionKeeper для всех операций

### Services
- [ ] Создать основной сервис бизнес-логики
- [ ] Создать ServiceProviderManager

### UI
- [ ] Создать главную панель (наследник AppDockControl)
- [ ] Зарегистрировать в меню "Модули"
- [ ] Зарегистрировать ContentCallback
- [ ] Добавить DebugLogger для отладки

### Отладка
- [ ] Включить DebugLogger.IsEnabled = true
- [ ] Проверить логи на рабочем столе
- [ ] Протестировать SessionKeeper (нет утечек)

### Сервер (если нужен)
- [ ] Создать отдельный проект для сервера
- [ ] Добавить ссылки на DLL из папки Server IPS PLM
- [ ] Зарегистрировать обработчики событий

---

## Логирование

### DebugLogger
```csharp
public static class DebugLogger
{
    public static bool IsEnabled { get; set; } = false;
    private static readonly object _lock = new object();
    private static string LogPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
        "МойМодуль-Debug.log");

    public static void Log(string message)
    {
        if (!IsEnabled) return;

        lock (_lock)
        {
            string line = $"[{DateTime.Now:HH:mm:ss.fff}] {message}";
            File.AppendAllText(LogPath, line + Environment.NewLine);
            System.Diagnostics.Debug.WriteLine(line);
        }
    }

    public static void LogError(string message, Exception ex)
    {
        Log($"ERROR: {message}");
        Log($"  Exception: {ex.Message}");
        Log($"  StackTrace: {ex.StackTrace}");
    }

    public static void Clear()
    {
        if (File.Exists(LogPath))
            File.Delete(LogPath);
    }
}
```

### Паттерн использования
```csharp
public void МойМетод()
{
    DebugLogger.Log("[МойКласс] Начало операции...");
    try
    {
        // код
        DebugLogger.Log("[МойКласс] Успешно завершено");
    }
    catch (Exception ex)
    {
        DebugLogger.LogError("[МойКласс] Ошибка", ex);
        throw;
    }
}
```

---

## Полезные ссылки на код

| Что нужно | Где смотреть |
|-----------|--------------|
| Entry Point клиента | `IPSPlanModule.cs` |
| Entry Point сервера | `IPS-Plan.Server/IpsPlanServerPackage.cs` |
| Работа с SessionKeeper | `Data/WorkPlanRepository.cs` |
| SQL запросы | `WorkPlanRepository.GetAllWorkPlanItems()` |
| Модель с иерархией | `Entities/WorkPlanItem.cs` |
| UI с деревом | `UI/Wpf/WorkPlanGridControl.xaml` |
| Кэширование метаданных | `Data/MetaDataService.cs` |
| Логирование | `DebugLogger.cs` |
| Серверный обработчик | `IPS-Plan.Server/Handlers/SignatureHandler.cs` |
