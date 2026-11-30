# FlowORM.Net Sample API

This project is an end-to-end example of using **FlowORM.Net** from an ASP.NET Core application with a normal **Controller → Application Service → IDataRepository** structure.

The controller does not know how the ORM works internally. `CustomerController` talks to `ICustomerService`; `CustomerService` uses one injected `IDataRepository` for every model type.

The core `DefaultExtensionService` persists dynamic Customer extension values automatically using the currently selected database provider.

## 1. Select a provider

Edit `appsettings.json`.

SQL Server:

```json
{
  "FlowOrm": {
    "Provider": "SqlServer",
    "Host": "localhost",
    "Port": 1433,
    "Database": "FlowOrmSample",
    "Username": "sa",
    "Password": "CHANGE_ME"
  }
}
```

MongoDB:

```json
{
  "FlowOrm": {
    "Provider": "MongoDb",
    "Host": "localhost",
    "Port": 27017,
    "Database": "FlowOrmSample",
    "Username": null,
    "Password": null
  }
}
```

The rest of the application code is unchanged when switching providers.

## 2. Model

`Customer` inherits from `DBModel`, so it is automatically persisted. `[Extendable]` enables dynamic extension values.

```csharp
[Extendable]
public sealed class Customer : DBModel
{
    public string Name { get; set; } = string.Empty;

    [Unique]
    [DBColumn(Size = 150)]
    public string Email { get; set; } = string.Empty;

    public string Phone { get; set; } = string.Empty;

    [DefaultOnReturn]
    [NotSearchable]
    public string Password { get; set; } = string.Empty;

    public CustomerStatus Status { get; set; }
}
```

By convention:

- table/collection name is `Customer`;
- `Code` is generated automatically when empty;
- generated code uses the model prefix plus a random suffix, for example `CUS-A7K4M2X9PQ`;
- `Code` is unique;
- normal string properties are searchable unless `[NotSearchable]` is used;
- `Password` is reset before normal query results are returned because of `[DefaultOnReturn]`;
- delete is soft-delete unless the model has `[HardDelete]`.

## 3. Registration

`Program.cs` calls `AddFlowOrm`, then registers either SQL Server or MongoDB.

```csharp
builder.Services.AddFlowOrm(
    options =>
    {
        options.Database = provider;
        options.Connection.Host = "localhost";
        options.Connection.Port = 1433;
        options.Connection.Database = "FlowOrmSample";
        options.Connection.Username = "sa";
        options.Connection.Password = "CHANGE_ME";

        options.DefaultStringLength = 50;
        options.EnumStorage = EnumStorage.String;
        options.CodeGeneration.Length = 10;
        options.Batch.Save = 100;
        options.Batch.Select = 100;
        options.Concurrency.Enabled = true;
        options.AutoMigration = true;
    },
    typeof(Customer).Assembly,
    typeof(DBExtensionDefinition).Assembly);
```

Provider registration:

```csharp
builder.Services.AddFlowOrmSqlServer();
```

or:

```csharp
builder.Services.AddFlowOrmMongoDB();
```

The core registration already includes the database-backed extension service, so the sample only registers its application service:

```csharp
builder.Services.AddScoped<ICustomerService, CustomerService>();
```

## 4. Optimistic concurrency

Concurrency protection is enabled by default. A loaded `Customer` carries its current `Version`; a successful update or soft delete increments that version. If another request has already changed the record, `Save` throws `DBConcurrencyException` instead of overwriting the newer data.

```csharp
var customer = await _repository.GetByCode<Customer>(code, cancellationToken);
customer!.Phone = "08000000000";
customer.DataState = DataState.Changed;
await _repository.Save(customer, cancellationToken);
```

Configure it globally with:

```csharp
options.Concurrency.Enabled = true;
```

A model that intentionally permits last-write-wins can use `[DisableConcurrencyCheck]`.

## 5. Controller → service pattern

The controller injects only the application service:

```csharp
public sealed class CustomerController : ControllerBase
{
    private readonly ICustomerService _service;

    public CustomerController(ICustomerService service)
    {
        _service = service;
    }
}
```

The application service injects one generic repository and the transaction manager:

```csharp
public CustomerService(
    IDataRepository repository,
    IDBTransactionManager transactionManager,
    FlowOrmOptions options)
```

The repository is not tied to one model type. Specify the model on each call, for example `Select<Customer>()`, `Save<Inventory>()`, or `GetByCode<DBExtensionDefinition>()`.

This keeps HTTP concerns out of the data layer and keeps ORM-specific calls out of controllers.

## 6. IDataRepository methods demonstrated by CustomerService

### Select with SearchParam

```csharp
var search = new SearchParam();
search.Filters.Add(
    new SearchFilter
    {
        Field = nameof(Customer.Status),
        Operator = SearchOperator.EQ,
        Value = CustomerStatus.Active
    });

var result = await _repository.Select<Customer>(
    search,
    skip: 0,
    limit: 100,
    cancellationToken,
    batch: 100);
```

`limit: 0` means return all matching records. Internally the ORM still reads in batches and never sends a physical batch larger than 500.

### SelectDynamic with selected fields

`SelectDynamic` returns `PagedResult<dynamic>` and includes only the fields requested in `SearchParam.Fields` plus any explicitly selected joined fields.

```csharp
var search = new SearchParam
{
    Fields = new List<string>
    {
        nameof(Customer.Code),
        nameof(Customer.FirstName),
        nameof(Customer.LastName),
        nameof(Customer.Email)
    }
};

var result = await _repository.SelectDynamic<Customer>(
    search,
    skip: 0,
    limit: 100,
    cancellationToken,
    batch: 100);
```

The sample API exposes the same operation through `POST /customer/SelectDynamic`. A minimal request body is:

```json
{
  "fields": ["Code", "FirstName", "LastName", "Email"],
  "filters": [],
  "joins": [],
  "orderBy": []
}
```

Only the selected fields are materialized into each dynamic result object.

### Select with expression

```csharp
var result = await _repository.Select<Customer>(
    customer => customer.Status == CustomerStatus.Active,
    skip: 0,
    limit: 100,
    cancellationToken,
    batch: null);
```

### SelectSingle with SearchParam

```csharp
var search = new SearchParam();
search.Filters.Add(
    new SearchFilter
    {
        Field = nameof(Customer.Email),
        Operator = SearchOperator.EQ,
        Value = "user@example.com"
    });

var customer = await _repository.SelectSingle<Customer>(
    search,
    cancellationToken);
```

### SelectSingle with expression

```csharp
var customer = await _repository.SelectSingle<Customer>(
    item => item.Email == "user@example.com",
    cancellationToken);
```

### GetByCode

```csharp
var customer = await _repository.GetByCode<Customer>(
    "CUS-A7K4M2X9PQ",
    cancellationToken);
```

### Generic string search

```csharp
var result = await _repository.Search<Customer>(
    "Akintunde",
    search: null,
    skip: 0,
    limit: 100,
    cancellationToken,
    batch: null);
```

All eligible string fields are searched automatically. `[NotSearchable]` excludes a field. `Tenant` participates only when `Search.IncludeTenantCode` is enabled.

### Count with SearchParam

```csharp
var total = await _repository.Count<Customer>(
    search,
    cancellationToken);
```

The result type is `long`.

### Count with expression

```csharp
var total = await _repository.Count<Customer>(
    customer => customer.Status == CustomerStatus.Active,
    search: null,
    cancellationToken);
```

### Save one model

`DataState` decides what persistence operation occurs.

Insert:

```csharp
var customer = new Customer
{
    Name = "ABC Limited",
    Email = "info@abc.test",
    Status = CustomerStatus.Active,
    DataState = DataState.New
};

await _repository.Save(customer, cancellationToken);
```

Update:

```csharp
customer.Name = "ABC Nigeria Limited";
customer.DataState = DataState.Changed;
await _repository.Save(customer, cancellationToken);
```

Delete:

```csharp
customer.DataState = DataState.Removed;
await _repository.Save(customer, cancellationToken);
```

Normal models are soft-deleted. `[HardDelete]` changes `Removed` to a physical delete.

### Save a batch

```csharp
await _repository.Save(
    customers,
    cancellationToken,
    batch: 250);
```

The configured/default batch is 100. A supplied or configured batch above 500 is physically capped at 500. The logical Save still processes the complete collection.

### GenerateDebugQuery

```csharp
var query = _repository.GenerateDebugQuery<Customer>(
    search,
    skip: 0,
    limit: 100);
```

SQL Server returns SQL with debug values embedded. MongoDB returns its provider-specific readable query representation. The generated debug query is for inspection only and is not used for execution.

## 6. Dynamic extensions

The sample Customer model is `[Extendable]`.

An extension has two parts:

1. a definition stored in `__DBExtensionDefinition`;
2. a record value stored in `__DBExtensionValue`.

### Create an extension definition

POST `/customer/Extension/Definition`:

```json
{
  "fieldCode": "CREDIT_LIMIT",
  "fieldName": "Credit Limit",
  "dataType": 3,
  "required": false,
  "size": null,
  "defaultValue": null,
  "dataState": 1
}
```

The service automatically sets:

```csharp
definition.ModelName = nameof(Customer);
```

When:

```csharp
options.Extensions.RequirePublish = false;
```

saving the definition also sets:

```csharp
definition.Published = true;
```

so it is immediately available.

### Manual publishing

Enable:

```json
{
  "FlowOrm": {
    "Extensions": {
      "RequirePublish": true
    }
  }
}
```

A newly saved definition can remain unpublished. Publish it with:

```http
POST /customer/Extension/Publish/{definitionCode}
```

The service loads the definition by its ORM `Code`, changes `Published` to `true`, sets `DataState.Changed`, and saves it.

### Load extension values

Normal Customer reads automatically call `IExtensionService.Load`. `DefaultExtensionService` loads all active Customer extension definitions and values in batches, then fills:

```csharp
customer.Extended
```

Example returned structure:

```json
{
  "code": "CUS-A7K4M2X9PQ",
  "name": "ABC Limited",
  "extended": {
    "CREDIT_LIMIT": {
      "code": "CREDIT_LIMIT",
      "name": "Credit Limit",
      "dataType": 3,
      "required": false,
      "size": null,
      "data": 500000
    }
  }
}
```

Definitions without a stored value are still returned with `data` equal to the definition default or `null`.

### Save an extension value

POST:

```http
POST /customer/{customerCode}/Extension/CREDIT_LIMIT
```

body:

```json
500000
```

The service:

1. loads the Customer;
2. verifies `CREDIT_LIMIT` is defined/published;
3. sets `customer.Extended["CREDIT_LIMIT"].Data`;
4. changes the Customer to `DataState.Changed`;
5. calls `IDataRepository.Save`;
6. `DefaultExtensionService.Save` writes the extension value using the same business transaction.

Required extension fields are validated before their values are written. String extensions also enforce the definition size when supplied.

## 7. SearchParam examples

Contains:

```csharp
search.Filters.Add(
    new SearchFilter
    {
        Field = nameof(Customer.Name),
        Operator = SearchOperator.Contains,
        Value = "ABC"
    });
```

IN:

```csharp
search.Filters.Add(
    new SearchFilter
    {
        Field = nameof(Customer.Status),
        Operator = SearchOperator.In,
        Value = new[]
        {
            CustomerStatus.Active,
            CustomerStatus.Suspended
        }
    });
```

Between:

```csharp
search.Filters.Add(
    new SearchFilter
    {
        Field = nameof(Customer.CreatedAt),
        Operator = SearchOperator.Between,
        Value = new[]
        {
            DateTime.UtcNow.AddDays(-30),
            DateTime.UtcNow
        }
    });
```

Projection:

```csharp
search.Fields.Add(nameof(Customer.Code));
search.Fields.Add(nameof(Customer.Name));
search.Fields.Add(nameof(Customer.Email));
```

Ordering:

```csharp
search.OrderBy.Add(
    new SearchOrder
    {
        Field = nameof(Customer.Name),
        Descending = false
    });
```

## 8. Startup schema handling

The SQL Server provider discovers the registered models and awaits migration
during startup. Set `FlowOrm:AutoMigration` to `false` to skip it.

### Try the SQL Server migration sample

Use a disposable database. Set your local SQL Server password in
`FlowOrm__Password` before running the sample. The sample defaults to
`localhost:1433`; set `FlowOrm__Host` and `FlowOrm__Port` for another instance.

```bash
FlowOrm__Provider=SqlServer FlowOrm__Database=FlowOrmMigrationSample \
FlowOrm__AutoMigration=true dotnet run --project samples/FlowORM.Net.Sample.Api
```

The SQL login needs permission to create the database if it does not already exist,
and sufficient permissions to read its schema and apply changes.

The models in `SqlMigrationModels.cs` create these SQL objects:

| Table | Expected schema |
|---|---|
| `MigrationAccount` | Primary key on `(Tenant, AccountNumber)`, unique FlowORM identity on `(Tenant, Code)`, and composite uniqueness on `(Tenant, Username, FullName)) |
| `MigrationAccountEntry` | Two foreign keys to `MigrationAccount(Tenant, Code)` and an index on `(Tenant, AccountCode, PostedAt DESC)` |

After the first start, connect to `FlowOrmMigrationSample` and run:

```sql
EXEC sys.sp_help N'dbo.MigrationAccount';
EXEC sys.sp_help N'dbo.MigrationAccountEntry';
SELECT TOP (20) * FROM dbo.__DBMigrationLog ORDER BY StartedAt DESC;

INSERT dbo.MigrationAccount
    (Tenant, Code, AccountNumber, Username, FullName, Status, LegacyNote, Version, CreatedAt)
VALUES
    (N'DEMO', N'ACC-1', N'1001', N'ada', N'Ada Okafor', 1, N'Keep this value', 1, SYSUTCDATETIME());

INSERT dbo.MigrationAccountEntry
    (Tenant, Code, AccountCode, BillingAccountCode, PostedAt, Version, CreatedAt)
VALUES
    (N'DEMO', N'ENTRY-1', N'ACC-1', N'ACC-1', SYSUTCDATETIME(), 1, SYSUTCDATETIME());
```

Try these model edits one at a time and restart after each one:

1. Expand `MigrationAccount.FullName` from size `100` to `120`. Check the new size
   and confirm the existing account survived.
2. Change `Status` to `EnumStorage.String` and restart. The populated column is
   preserved and the migration log explains why. Add `[ConvertEnumStorage]` to
   `Status` and restart again. The value `1` becomes `Active`.
3. Remove the `LegacyNote` property and restart. The log reports the populated
   column was preserved. Add `[ForceRemoveColumn("LegacyNote")]` to
   `MigrationAccount` and restart to drop it.
4. Restart without editing any models. Inspect the latest summary to verify
   the tables already match.

To retire a whole table, remove its model and explicitly authorize its physical SQL
name with `options.Migrations.TablesToDrop.Add("TableName")`. This option targets
`dbo` tables. Existing references from retained tables must be resolved before the
drop can succeed.

The MongoDB sample continues to call its index synchronizer during startup.

## 9. Multi-tenancy

Enable:

```json
{
  "FlowOrm": {
    "MultiTenancy": {
      "Enabled": true,
      "JwtClaim": "tenant"
    }
  }
}
```

`AddFlowOrmAspNetCore()` supplies JWT-backed tenant/user providers. When tenancy is enabled, the provider automatically scopes reads and writes to the current tenant. Making `Tenant` searchable does not disable tenant isolation.

## 10. Suggested first run

1. Set the connection values in `appsettings.json`.
2. Start SQL Server or MongoDB.
3. Run the API.
4. Save a Customer with `DataState.New`.
5. Fetch it with `GetByCode`.
6. Search for it with `/customer/Search`.
7. Create a `CREDIT_LIMIT` extension definition.
8. Fetch the Customer again and confirm the definition appears under `Extended`.
9. Set the Customer's `CREDIT_LIMIT` value.
10. Fetch the Customer again and confirm the typed extension value is returned.
11. Use `/customer/GenerateDebugQuery` to inspect the generated provider query.

This sample intentionally keeps the HTTP layer thin and shows the ORM from an application-service layer, which is the recommended pattern for larger applications.

## Repository transaction example

`POST /customer/SaveTransaction` demonstrates a business operation that saves `Customer` and `Inventory` records inside one `IDBTransactionManager.Execute` call:

```csharp
return await _transactionManager.Execute(
    async () =>
    {
        var savedCustomers = await _repository.Save(
            customers,
            cancellationToken);

        if (inventories.Count > 0)
        {
            await _repository.Save(
                inventories,
                cancellationToken);
        }

        return savedCustomers;
    },
    cancellationToken);
```

The transaction manager owns begin/commit/rollback. Repository operations inside the callback reuse the active scoped transaction, so if the inventory save fails the customer save is rolled back as part of the same logical operation.

## Global models and ignored properties

When multi-tenancy is enabled, normal `DBModel` types are tenant scoped. Use `[Global]` for shared reference data that should not require or persist a tenant:

```csharp
[Global]
public sealed class Country : DBModel
{
    public string Name { get; set; } = string.Empty;

    [Ignore]
    public string? DisplayLabel { get; set; }
}
```

`DisplayLabel` is runtime-only and is excluded from SQL Server and MongoDB persistence. `Country` is available to every tenant and the inherited `Tenant` property is not persisted.

## Fetch all with `limit: 0`

```csharp
var countries = await repository.Select<Country>(
    limit: 0,
    cancellationToken: cancellationToken);
```

`limit: 0` means all matching records. The repository still reads internally in configured batches so provider operations remain bounded.

## Automatic stale-data cleanup

The sample `appsettings.json` includes optional error-log retention settings. For example, to retain 60 days of error logs and clean them every quarter:

```json
"ErrorLog": {
  "Enabled": true,
  "AutoDeleteEnabled": true,
  "RetentionDays": 60,
  "CleanupCron": "0 0 1 */3 *"
}
```

The cron is evaluated in UTC. At each run FlowORM physically deletes error-log records whose `CreatedAt` is older than 60 days.

Custom models can opt in directly:

```csharp
[AutoDelete(60, "0 0 1 * *")]
public sealed class TemporaryImport : DBModel
{
}
```

## New feature examples

### Sum

`Customer.Status` is indexed with `[Index]` and the sample exposes `GET /customer/SumActiveCreditLimit`, which executes:

```csharp
_repository.Sum<Customer, decimal>(
    customer => customer.CreditLimit,
    customer => customer.Status == CustomerStatus.Active,
    cancellationToken: cancellationToken);
```

### Full connection string

You may replace the individual Host/Port/DatabaseName credentials in `Program.cs` with:

```csharp
options.Connection.ConnectionString =
    configuration.GetConnectionString("FlowOrm");
```

A non-empty full connection string takes precedence over the individual connection properties.

### MongoDB nested/dictionary queries

For Mongo-only document models, expressions can address nested properties and dictionary values:

```csharp
await repository.Select<Product>(
    product => product.Attributes["Color"] == "Black",
    cancellationToken: cancellationToken);

await repository.Select<CustomerDocument>(
    customer => customer.Address.City == "Lagos",
    cancellationToken: cancellationToken);
```

The same dotted paths can be supplied through `SearchParam` and used for sorting and `SelectDynamic` projections.

### Upsert

`DBModel.Upsert` is a MongoDB last-write-wins feature for `DataState.Changed` models. It is intentionally rejected for concurrency-protected models. See the root README for the full behavior and `[DisableConcurrencyCheck]` requirement.

## Scoped work and no-count reads

`ScopedExecutionExamples` is registered and demonstrates `IFlowOrmExecutor.Run`, mixed-model `Transaction`, and `Select(includeTotal: false)` for workers. It does not execute automatically. Existing request-scoped customer endpoints retain counted pagination. See the root README for tenant overrides, `TotalCalculated` and callback lifetime rules. The custom sample extension service observes the operation tenant through `FlowOrmExecutionContext`.


### Opt-in reference validation

See `Invoice.cs`, `ActiveCustomerReferenceRule.cs`, and `ReferenceValidationExamples.cs`.

```csharp
await ReferenceValidator.ValidateReference(invoice, repository);
await repository.Save(invoice);
```

The rule requires an active customer. Validation is explicitly invoked by the application; normal `Save` never runs it automatically. Metadata is cached lazily in the static `ModelReferenceCache`.
