# Diagrams

How Health360 is put together **as built**. Planned parts (goals, costs, labs, supplements) are in [PLAN.md](PLAN.md) and are left out here. GitHub renders these [Mermaid](https://mermaid.js.org/) diagrams; the source is text, so change a diagram in the same pull request as the code it shows.

The class diagrams show the types that carry the design and their main members, not every type or overload.

- Structure: [system context](#system-context) · [projects](#project-dependencies)
- UML class diagrams: [app services](#class-diagram-app-services) · [offline data and sync](#class-diagram-offline-data-and-sync) · domain: [physiology and nutrition](#class-diagram-domain-physiology-and-nutrition), [training and units](#class-diagram-domain-training-and-units) · [API](#class-diagram-api)
- Data: [identity and body](#database-identity-and-body) · [training](#database-training) · [nutrition](#database-nutrition) · [who receives which rows](#sync-streams)
- Behaviour: [sign-in and account binding](#sequence-sign-in-and-account-binding) · [offline write and upload](#sequence-offline-write-and-upload) · [barcode lookup](#sequence-barcode-lookup) · [label OCR](#sequence-label-ocr) · [what the app shell shows](#state-app-shell) · [a queued write](#state-a-queued-write)

## System context

```mermaid
flowchart LR
    user([Household member])
    subgraph device["Android phone or Windows PC"]
        app["Health360 app<br/>.NET MAUI Blazor Hybrid"]
        sqlite[("Local SQLite<br/>PowerSync")]
        app <--> sqlite
    end
    subgraph supabase["Supabase"]
        auth["Auth<br/>emailed codes"]
        rest["PostgREST"]
        pg[("Postgres<br/>with RLS")]
        storage["Storage<br/>progress-photos"]
        rest --> pg
    end
    ps["PowerSync service<br/>Sync Streams"]
    api["Health360.Server<br/>ASP.NET Core API"]
    claude["Anthropic API"]
    off["Open Food Facts"]
    usda["USDA FoodData Central"]

    user --> app
    app -- "sign in, refresh" --> auth
    app -- "queued writes, food search" --> rest
    app -- "photo files" --> storage
    ps -- "authorized rows" --> app
    pg -- "logical replication" --> ps
    app -- "barcode, label photo" --> api
    api -- "checks the session" --> auth
    api -- "queries as the user" --> pg
    api -- "label OCR" --> claude
    api --> off
    api --> usda
```

The app reads and writes its local database. The API is used only for online work: barcode sources and AI. No production deployment exists yet (PLAN.md §3, step 5).

## Project dependencies

An arrow means "references". `Health360.Core.slnf` is everything except `Health360.Maui`.

```mermaid
flowchart BT
    domain["Domain<br/>pure calculations"]
    contracts["Contracts<br/>payloads, validators"]
    localdb["LocalDb<br/>offline database, sync"]
    ui["UI<br/>Razor screens, services"]
    maui["Maui<br/>Android and Windows host"]
    server["Server<br/>API"]
    importers["tools/importers"]
    drift["tools/drift"]
    evals["evals/Health360.Evals"]

    contracts --> domain
    localdb --> contracts
    ui --> localdb
    ui --> contracts
    ui --> domain
    maui --> ui
    maui --> localdb
    server --> contracts
    server --> domain
    importers --> domain
    drift --> localdb
    evals --> server
```

Each project has a test project under `tests/` except `Maui` and `Contracts`; the contracts are covered by the UI, local database, server and evals tests. `Health360.Sync.Tests` also tests `LocalDb`, against real Supabase and PowerSync services.

## Class diagram: app services

Screens in `Health360.UI` inject these singletons. The interfaces are filled in by the host, `Health360.Maui`, so the UI project has no platform code and runs in tests on Linux.

```mermaid
classDiagram
    direction LR

    class AuthService {
        +AuthStatus Status
        +string UserId
        +string Email
        +InitializeAsync()
        +SendCodeAsync(email)
        +VerifyCodeAsync(email, code)
        +SignOutAsync(discardUnsynced) UnsyncedChanges
    }
    class SessionManager {
        +AuthSession Current
        +RestoreAsync()
        +StartAsync(session)
        +EndAsync()
        +GetTokenAsync() SessionToken
    }
    class SupabaseAuthClient {
        +SendCodeAsync(email)
        +VerifyCodeAsync(email, code) AuthSession
        +SignOutAsync(accessToken)
    }
    class ILocalAccount {
        <<interface>>
        +BindAsync(userId)
        +ConnectAsync(userId)
        +DisconnectAsync()
        +ClearAsync()
        +UnsyncedAsync() UnsyncedChanges
    }
    class LocalAccount
    class ISupabaseSession {
        <<interface>>
        +GetTokenAsync() SessionToken
    }
    class ISessionStore {
        <<interface>>
        +LoadAsync() AuthSession
        +SaveAsync(session)
        +ClearAsync()
    }
    class SecureSessionStore {
        <<Maui>>
    }

    class ProfileService {
        +Profile
        +UnitPrefs
    }
    class BodyData {
        +Measurements
        +Pins
        +Profile(asOf) PhysiologyProfile
        +AddAsync(entries)
        +DeleteAsync(id)
        +PinMeasurementAsync(id)
    }
    class WorkoutService {
        +StartAsync(templateId, scheduledId)
        +CompleteSetAsync(setId)
        +FinishAsync(sessionId)
        +SaveCardioAsync(entry, physiology, zones)
    }
    class FoodService {
        +SearchAsync(query)
        +LookUpBarcodeAsync(code)
        +LogRecipeAsync(recipeId, meal, date)
        +SaveMealAsync(name, entryIds)
        +SaveTargetsAsync(settings)
        +UpdateEntryAsync(entryId, edit)
        +UpdateFoodAsync(shown, input)
    }
    class LabelScanService {
        +IsAvailable
        +HasPhotoAiAsync() bool
        +SetPhotoAiAsync(granted)
        +ReadAsync(jpeg) LabelReadResult
    }
    class RestTimerService
    class SyncState {
        +Connected
        +HasSynced
        +Pending
        +Failed
        +RetryAsync(id)
        +DiscardAsync(id)
    }

    class IPhotoCapture {
        <<interface>>
        +TakeAsync() CapturedPhoto
    }
    class IBarcodeScanner {
        <<interface>>
        +ScanAsync() BarcodeScan
    }
    class ILabelCamera {
        <<interface>>
        +IsAvailable
        +TakeAsync() LabelShot
    }
    class IRestNotifications {
        <<interface>>
        +ScheduleAsync(deadline)
        +CancelAsync()
    }
    class IDeviceLocale {
        <<interface>>
    }
    class MauiPhotoCapture {
        <<Maui>>
    }
    class MauiBarcodeScanner {
        <<Maui>>
    }
    class MauiLabelCamera {
        <<Maui>>
    }
    class MauiRestNotifications {
        <<Maui>>
    }

    AuthService --> SessionManager
    AuthService --> SupabaseAuthClient
    AuthService --> ILocalAccount
    SessionManager --> SupabaseAuthClient
    SessionManager --> ISessionStore
    ISupabaseSession <|.. SessionManager
    ILocalAccount <|.. LocalAccount
    ISessionStore <|.. SecureSessionStore

    ProfileService --> AuthService
    ProfileService --> IDeviceLocale
    BodyData --> ProfileService
    WorkoutService --> ProfileService
    FoodService --> ProfileService
    LabelScanService --> ProfileService
    RestTimerService --> WorkoutService
    RestTimerService --> ProfileService
    RestTimerService --> IRestNotifications

    IPhotoCapture <|.. MauiPhotoCapture
    IBarcodeScanner <|.. MauiBarcodeScanner
    ILabelCamera <|.. MauiLabelCamera
    IRestNotifications <|.. MauiRestNotifications
```

`ProfileService`, `BodyData`, `WorkoutService`, `FoodService`, `LabelScanService` and `SyncState` also take the PowerSync database, shown in the next diagram. `IPhotoCapture`, `IBarcodeScanner` and `ILabelCamera` are used by the screens directly.

## Class diagram: offline data and sync

`Health360.LocalDb`. Queries are static classes over the PowerSync database; the objects below handle account binding, uploads, photos and online reads.

```mermaid
classDiagram
    direction LR

    class LocalDatabase {
        +PowerSyncDatabase Db
        +BindToUserAsync(userId)
        +ConnectAsync(userId)
        +DisconnectAsync()
        +ClearAsync()
        +HasSyncedAsync(db)$ bool
    }
    class IDatabaseOwnerStore {
        <<interface>>
        +Load() string
        +Save(userId)
        +Forget()
    }
    class PreferencesOwnerStore {
        <<Maui>>
    }
    class SupabaseConnector {
        +FetchCredentials()
        +UploadData(db)
    }
    class IPowerSyncBackendConnector {
        <<PowerSync SDK>>
    }
    class Uploads {
        <<static>>
        +UploadPendingAsync(db, writer, clock)$
        +IsPermanentError(code)$ bool
        +RetryFailedUploadAsync(db, id, writer, clock)$ RetryResult
        +DiscardFailedUploadAsync(db, id)$
    }
    class IRemoteWriter {
        <<interface>>
        +PutAsync(table, id, data)
        +PatchAsync(table, id, data)
        +DeleteAsync(table, id)
    }
    class PostgrestWriter
    class ISupabaseSession {
        <<interface>>
        +GetTokenAsync() SessionToken
    }
    class AppSchema {
        <<static>>
        +ServerColumnTypes$
        +UploadableTables$
        +InsertOnlyTables$
    }

    class PhotoUploader {
        +AddAsync() string
        +DeleteAsync(profileId, id)
        +ProcessAsync() PhotoUploadReport
        +ClearAsync(clear)
    }
    class PhotoLibrary {
        +ThumbnailAsync(profileId, id) PhotoImage
        +PhotoAsync(profileId, id) PhotoImage
    }
    class IPhotoFileStore {
        <<interface>>
    }
    class DirectoryPhotoFileStore
    class IPhotoStorage {
        <<interface>>
    }
    class SupabasePhotoStorage

    class ApiClient {
        +GetAsync(path) ApiResponse
        +PostJsonAsync(path, json) ApiResponse
    }
    class BarcodeLookup {
        +LookUpAsync(code) BarcodeLookupResult
    }
    class IBarcodeOnlineSource {
        <<interface>>
        +FindAsync(gtin) BarcodeStepResult
    }
    class ApiBarcodeSource
    class ILabelReader {
        <<interface>>
        +ReadAsync(jpeg) LabelReadResult
    }
    class ApiLabelReader
    class ICatalogueSearch {
        <<interface>>
        +SearchAsync(query, limit) CatalogueSearchResult
    }
    class PostgrestCatalogueSearch
    class QueryClasses {
        <<static, one per area>>
        Profiles, Consents, FailedUploads
        Measurements, MetricPins, ProgressPhotos
        WorkoutPlans, WorkoutLog, CardioLog
        FoodLibrary, FoodLog, Recipes, SavedMeals
        FoodFavorites, WaterLog, WaterTargetStore
    }

    LocalDatabase --> SupabaseConnector
    LocalDatabase --> IDatabaseOwnerStore
    LocalDatabase --> PhotoUploader
    IDatabaseOwnerStore <|.. PreferencesOwnerStore
    IPowerSyncBackendConnector <|.. SupabaseConnector
    SupabaseConnector --> ISupabaseSession
    SupabaseConnector --> IDatabaseOwnerStore
    SupabaseConnector --> IRemoteWriter
    SupabaseConnector ..> Uploads
    Uploads ..> AppSchema
    Uploads ..> IRemoteWriter
    IRemoteWriter <|.. PostgrestWriter

    PhotoLibrary --> PhotoUploader
    PhotoLibrary --> IPhotoFileStore
    PhotoLibrary --> IPhotoStorage
    PhotoUploader --> IPhotoFileStore
    PhotoUploader --> IPhotoStorage
    IPhotoFileStore <|.. DirectoryPhotoFileStore
    IPhotoStorage <|.. SupabasePhotoStorage

    BarcodeLookup --> "0..*" IBarcodeOnlineSource
    IBarcodeOnlineSource <|.. ApiBarcodeSource
    ApiBarcodeSource --> ApiClient
    ILabelReader <|.. ApiLabelReader
    ApiLabelReader --> ApiClient
    ApiClient --> ISupabaseSession
    ApiClient --> IDatabaseOwnerStore
    ICatalogueSearch <|.. PostgrestCatalogueSearch
```

## Class diagram: domain, physiology and nutrition

`Health360.Domain`: immutable records and pure functions. Formulas and sources are in [calculations.md](calculations.md).

```mermaid
classDiagram
    direction TB

    class PhysiologyInputs
    class PhysiologyProfile {
        +double WeightKg
        +double FatFreeMassKg
        +ProfileValue BodyFat
        +ProfileValue Rmr
        +ProfileValue MaxHr
        +ProfileValue RestingHr
        +ProfileValue Lthr
        +ProfileValue Vo2Max
        +Build(inputs)$ PhysiologyProfile
        +ZonesFor(sport) HeartRateZones
    }
    class ProfileValue {
        +string MetricCode
        +bool RetestSuggested
    }
    class Resolution {
        +bool IsEstimate
    }
    class Resolver {
        <<static>>
        +Resolve(measured, estimate, pin)$ Resolution
    }
    class Measured {
        +double Value
        +MeasurementSource Source
        +DateOnly MeasuredOn
        +SourceTier Tier
    }
    class Estimate
    class Pin
    class MaintenanceEnergy
    class HeartRateZones
    class HeartRateZone
    class HeartRateZoneRules {
        <<static>>
        +Derive(sport, inputs)$ HeartRateZones
    }

    class TargetSettings
    class NutritionTargets {
        <<static>>
        +Compute(settings, profile)$ DailyTargets
    }
    class DailyTargets
    class NutrientAmounts
    class NutrientTotal
    class RecipeIngredient
    class RecipeNutrition {
        <<static>>
        +Compute(ingredients, servings, cookedWeightG)$ RecipeNutritionResult
    }
    class RecipeNutritionResult
    class MicronutrientCoverage {
        <<static>>
    }
    class DietaryReferenceIntakes {
        <<static>>
    }
    class LabelReading
    class LabelChecks {
        <<static>>
        +Check(reading)$ LabelIssue[]
    }

    PhysiologyProfile *-- PhysiologyInputs
    PhysiologyProfile *-- "0..*" ProfileValue
    PhysiologyProfile *-- "0..1" MaintenanceEnergy
    PhysiologyProfile ..> HeartRateZoneRules
    PhysiologyProfile ..> Resolver
    ProfileValue *-- Resolution
    Resolver ..> Resolution
    Resolver ..> Pin
    Resolution o-- "0..1" Measured
    Resolution o-- "0..1" Estimate
    HeartRateZoneRules ..> HeartRateZones
    HeartRateZones *-- "1..*" HeartRateZone

    NutritionTargets ..> TargetSettings
    NutritionTargets ..> PhysiologyProfile
    NutritionTargets ..> DailyTargets
    RecipeIngredient *-- NutrientAmounts
    RecipeNutrition ..> RecipeIngredient
    RecipeNutrition ..> RecipeNutritionResult
    RecipeNutritionResult *-- NutrientTotal
    MicronutrientCoverage ..> NutrientTotal
    MicronutrientCoverage ..> DietaryReferenceIntakes
    LabelChecks ..> LabelReading
```

## Class diagram: domain, training and units

```mermaid
classDiagram
    direction LR

    class PhysiologyProfile
    class HeartRateZones
    class LiftedSet {
        +double WeightKg
        +int Reps
        +double E1rmKg
    }
    class NewRecord
    class WorkSet
    class ProgressionSuggestion

    class CardioEntry
    class CardioPhysiology {
        +From(profile)$ CardioPhysiology
    }
    class CardioZones {
        +From(zones)$ CardioZones
    }
    class CardioEnergy {
        <<static>>
        +Estimate(entry, physiology, zones)$ CardioEstimate
    }
    class CardioEstimate
    class Progression {
        <<static>>
        +Replay()$ ProgressionSuggestion
    }
    class PersonalRecords {
        <<static>>
        +Detect(earlier, set)$ NewRecord[]
    }
    class OneRepMax {
        <<static>>
    }
    class PlateLoading {
        <<static>>
    }

    class Quantity {
        +double Value
        +double Canonical
        +Create(kind, value, unit)$ Quantity
        +DisplayValue(unit) double
    }
    class Unit {
        +string Code
        +Dimension Dimension
        +Parse(code)$ Unit
    }

    CardioEnergy ..> CardioEntry
    CardioEnergy ..> CardioPhysiology
    CardioEnergy ..> CardioZones
    CardioEnergy ..> CardioEstimate
    CardioPhysiology ..> PhysiologyProfile
    CardioZones ..> HeartRateZones
    Quantity *-- Unit
    Progression ..> WorkSet
    Progression ..> ProgressionSuggestion
    PersonalRecords ..> LiftedSet
    PersonalRecords ..> NewRecord
```

## Class diagram: API

`Health360.Server`. Every endpoint except `GET /health` needs a verified `SignedInUser`, and database reads go through `IUserDatabase`, so RLS applies.

```mermaid
classDiagram
    direction LR

    class AccountEndpoints {
        <<static>>
        GET /me
        GET /profiles/id
    }
    class AiEndpoints {
        <<static>>
        POST /ai/hello
        POST /ai/label-ocr
    }
    class FoodEndpoints {
        <<static>>
        GET /foods/barcode/code/off
        GET /foods/barcode/code/usda
    }
    class SignedInUser {
        +UserId
        +ClaimsJson
    }
    class SupabaseSessionVerifier {
        +VerifyAsync()
    }
    class IUserDatabase {
        <<interface>>
        +RunAsync~T~(user, work) T
    }
    class UserDatabase
    class IAiConsents {
        <<interface>>
        +HasPhotoAiAsync(user) bool
    }
    class AiConsents
    class LabelOcrReader {
        +ReadAsync(jpeg, stillAllowed) LabelOcrResult
    }
    class StructuredClaude {
        +GenerateAsync~T~(request, type, validator) ClaudeResult
    }
    class ClaudeRequest {
        +System
        +Prompt
        +Effort
        +Jpegs
        +StillAllowed
    }
    class ClaudeResult~T~ {
        +ClaudeOutcome Outcome
        +T Value
        +AiUsage Usage
    }
    class IOpenFoodFactsCatalogue {
        <<interface>>
        +FindAsync(user, gtin14) BarcodeMatch
    }
    class OpenFoodFactsCatalogue
    class OpenFoodFactsClient {
        +FindAsync(gtin)
    }
    class OpenFoodFactsUpstreamBudget
    class UsdaBrandedClient {
        +FindAsync(gtin)
    }
    class UsdaUpstreamBudget

    SupabaseSessionVerifier <.. SignedInUser : verified by
    AccountEndpoints ..> SignedInUser
    AccountEndpoints ..> IUserDatabase
    IUserDatabase <|.. UserDatabase
    UserDatabase ..> SignedInUser

    AiEndpoints ..> IAiConsents
    AiEndpoints ..> LabelOcrReader
    AiEndpoints ..> StructuredClaude
    IAiConsents <|.. AiConsents
    AiConsents --> IUserDatabase
    LabelOcrReader --> StructuredClaude
    StructuredClaude ..> ClaudeRequest
    StructuredClaude ..> ClaudeResult

    FoodEndpoints ..> IOpenFoodFactsCatalogue
    FoodEndpoints ..> OpenFoodFactsClient
    FoodEndpoints ..> UsdaBrandedClient
    IOpenFoodFactsCatalogue <|.. OpenFoodFactsCatalogue
    OpenFoodFactsCatalogue --> IUserDatabase
    OpenFoodFactsClient --> OpenFoodFactsUpstreamBudget
    UsdaBrandedClient --> UsdaUpstreamBudget
```

## Database: identity and body

Key columns only. Rows owned by a user also carry `profile_id`; the lines to `profiles` are drawn here and left out of the next two diagrams. The migrations in `supabase/migrations` are the source of truth.

```mermaid
erDiagram
    profiles ||--o{ household_members : "is"
    households ||--o{ household_members : "has"
    households ||--o{ household_invites : "server only"
    households ||--o{ sharing_grants : "within"
    profiles ||--o{ sharing_grants : "grants"
    profiles ||--o{ consents : "decides"
    profiles ||--o{ measurement_groups : "owns"
    profiles ||--o{ measurements : "owns"
    profiles ||--o{ zone_sets : "owns"
    profiles ||--o{ metric_pins : "owns"
    profiles ||--o{ progress_photos : "owns"
    metric_definitions ||--o{ measurements : "metric_code"
    metric_definitions ||--o{ metric_pins : "metric_code"
    measurement_groups |o--o{ measurements : "group_id"
    measurement_groups |o--o{ zone_sets : "group_id"

    profiles {
        uuid id PK
        uuid user_id UK
        uuid managed_by
        jsonb unit_prefs
        float height_cm
    }
    household_members {
        uuid id PK
        uuid household_id FK
        uuid profile_id FK
        text role
    }
    sharing_grants {
        uuid id PK
        uuid profile_id FK
        uuid household_id FK
        uuid grantee_profile_id FK
        text category
    }
    measurements {
        uuid id PK
        uuid profile_id FK
        text metric_code FK
        float value
        text unit
        float value_canonical
        text source
    }
    metric_pins {
        uuid id PK
        text metric_code FK
        text target
        uuid measurement_id
    }
    progress_photos {
        uuid id PK
        text pose
        text storage_path
        text thumb_path
    }
```

`metric_pins.measurement_id` has no foreign key: a pin outlives the measurement it names. `reference_datasets` (import versions) and `private.deleted_rows` (delete tombstones, [ADR 0006](adr/0006-delete-wins-sync.md)) have no relations.

## Database: training

```mermaid
erDiagram
    households |o--o{ exercises : "custom, null for system"
    households ||--o{ training_locations : "has"
    training_locations |o--o{ programs : "at"
    programs |o--o{ scheduled_workouts : "schedules"
    workout_templates ||--o{ scheduled_workouts : "planned as"
    workout_templates ||--o{ template_exercises : "lists"
    exercises ||--o{ template_exercises : "uses"
    workout_templates |o--o{ workout_sessions : "started from"
    workout_sessions |o--o{ scheduled_workouts : "done by"
    workout_sessions ||--o{ session_exercises : "contains"
    exercises ||--o{ session_exercises : "uses"
    session_exercises ||--o{ set_logs : "has"
    set_logs ||--o{ personal_records : "sets"
    exercises ||--o{ personal_records : "for"
    workout_sessions ||--o| cardio_estimates : "same id, owner only"

    template_exercises {
        uuid id PK
        jsonb set_scheme
        jsonb progression
    }
    workout_sessions {
        uuid id PK
        jsonb energy_estimate "redacted summary"
    }
    session_exercises {
        uuid id PK
        uuid template_exercise_id "no foreign key"
    }
    set_logs {
        uuid id PK
        float weight
        text weight_unit
        float weight_kg
        float e1rm_kg
        bool is_pr
    }
```

## Database: nutrition

```mermaid
erDiagram
    households |o--o{ foods : "own, null for catalogue"
    households ||--o{ recipes : "has"
    recipes ||--o{ recipe_ingredients : "made of"
    foods ||--o{ recipe_ingredients : "used in"
    profiles ||--o{ food_log_entries : "logs"
    profiles ||--o| nutrition_targets : "sets"
    profiles ||--o{ saved_meals : "saves"
    saved_meals ||--o{ saved_meal_items : "holds"
    profiles ||--o{ food_favorites : "marks"
    profiles ||--o{ water_entries : "logs"
    profiles ||--o| water_targets : "sets"

    foods {
        uuid id PK
        text source
        text external_id
        text barcode
        text basis "per 100 g or ml"
        jsonb nutrients_100
        jsonb portions
    }
    recipe_ingredients {
        uuid id PK
        float quantity
        text unit
        float base_amount
    }
    food_log_entries {
        uuid id PK
        date local_date
        text meal
        jsonb nutrients "snapshot"
        jsonb incomplete_nutrients
    }
    food_favorites {
        uuid id PK "derived"
        uuid food_id "one of the three"
        uuid recipe_id
        uuid saved_meal_id
    }
    water_entries {
        uuid id PK
        date local_date
        float volume
        text volume_unit
        float volume_ml
    }
    water_targets {
        uuid id PK "derived"
        float volume
        text volume_unit
        float volume_ml
    }
    nutrients {
        text code UK
        text unit
    }
```

A log entry or saved-meal item is a snapshot: it has no foreign key to a food or recipe, so editing or deleting those never changes history. A favorite has none either: one whose target is gone is not listed. `nutrients` is the catalogue of codes used as keys in the nutrient maps.

## Sync streams

`powersync/sync-config.yaml`. The server decides what each device receives; the same ownership rules are enforced by RLS on every upload.

```mermaid
flowchart LR
    subgraph me["me: rows of my own profile"]
        m1["profiles, consents, sharing_grants"]
        m2["measurement_groups, measurements,<br/>zone_sets, metric_pins, progress_photos"]
        m3["workout_templates, template_exercises,<br/>workout_sessions, session_exercises, set_logs,<br/>cardio_estimates, programs,<br/>scheduled_workouts, personal_records"]
        m4["food_log_entries, nutrition_targets,<br/>saved_meals, saved_meal_items,<br/>food_favorites, water_entries, water_targets"]
    end
    subgraph household["household: rows of my households"]
        h1["households, household_members"]
        h2["custom exercises, training_locations"]
        h3["household foods, recipes, recipe_ingredients"]
    end
    subgraph reference["reference: every signed-in user"]
        r1["reference_datasets, metric_definitions,<br/>system exercises, nutrients"]
    end
    subgraph online["Never synced"]
        o1["food catalogue: read online"]
        o2["household_invites, private.deleted_rows:<br/>server only"]
    end
    subgraph localonly["Only on the device"]
        l1["failed_uploads, photo_uploads,<br/>photo_deletions, workout_state"]
    end
    me --> db[("Device SQLite")]
    household --> db
    reference --> db
    localonly --- db
```

## Sequence: sign-in and account binding

The database is bound to the user before any screen sees the session, so one person never inherits another's rows or unsent writes.

```mermaid
sequenceDiagram
    actor U as User
    participant A as AuthService
    participant S as Supabase Auth
    participant L as LocalDatabase
    participant P as PowerSync

    U->>A: email
    A->>S: send a 6-digit code
    U->>A: code
    A->>S: verify
    S-->>A: session
    A->>L: bind to this user
    opt database belongs to someone else, or to nobody known
        L->>L: clear rows, queued and quarantined writes, photo files
    end
    A->>A: save the session, publish SignedIn
    A->>L: connect
    L->>P: stream with the user's token
    P-->>L: me, household and reference rows
    Note over U,P: Offline later: the session and data stay, and writes queue.<br/>The device is cleared only by a sign-out the user asks for or by another user signing in.
```

## Sequence: offline write and upload

```mermaid
sequenceDiagram
    participant UI as Screen
    participant DB as Local SQLite
    participant C as SupabaseConnector
    participant R as PostgREST and Postgres
    participant P as PowerSync service
    participant D as Other device

    UI->>DB: write the row (client-made id)
    DB-->>UI: watched query updates at once
    Note over DB: The write waits in the queue while offline
    DB->>C: upload the next transaction
    C->>R: PUT, PATCH or DELETE with the user's token
    alt accepted
        R->>R: RLS check, recompute canonical values
        R-->>C: 2xx
        C->>DB: remove from the queue
        R->>P: logical replication
        P->>D: row, if a stream allows it
    else permanent error (constraint, RLS)
        R-->>C: error code
        C->>DB: move to failed_uploads, carry on
        Note over UI: Settings offers retry or discard
    else network, auth or server failure
        C--xR: no usable answer
        Note over C: The queue is kept and retried
    end
```

Photo files follow their own queue (`photo_uploads`) to Storage. An insert replayed after the row was deleted is skipped by the server ([ADR 0006](adr/0006-delete-wins-sync.md)).

## Sequence: barcode lookup

```mermaid
sequenceDiagram
    participant UI as Food tab
    participant B as BarcodeLookup
    participant DB as Local SQLite
    participant API as Health360.Server
    participant X as Open Food Facts
    participant U as USDA

    UI->>B: scanned or typed code
    B->>B: check digit, normalize to GTIN-14
    B->>DB: household foods with this code
    alt household food found
        B-->>UI: household foods (works offline)
    else
        B->>API: /foods/barcode/{code}/off
        API->>API: imported catalogue, read as the user
        opt not in the catalogue
            API->>X: product by code
        end
        API-->>B: match, not found or unavailable
        opt no match
            B->>API: /foods/barcode/{code}/usda
            API->>U: branded foods by GTIN
            API-->>B: match, not found or unavailable
        end
        B-->>UI: match fills the new-food form, or the sources that couldn't be reached
    end
    Note over UI: Nothing is saved until the user saves the form
```

## Sequence: label OCR

Claude reads the label; code checks it, and the user confirms it.

```mermaid
sequenceDiagram
    actor U as User
    participant App as App
    participant API as Health360.Server
    participant DB as Postgres (as the user)
    participant C as Claude

    U->>App: take a photo in the framing guide, or choose one
    App->>App: strip metadata, show the photo to check
    App->>App: photo_ai consent on this device?
    App->>API: POST /ai/label-ocr
    API->>API: valid JPEG with no metadata? (400)
    API->>DB: latest photo_ai decision
    alt no consent
        API-->>App: 403 consent_required
    else
        API->>C: photo and JSON schema
        C-->>API: structured output
        opt output fails validation
            API->>DB: consent still given?
            API->>C: one repair round
            C-->>API: structured output
        end
        API->>API: label arithmetic checks in Domain
        API-->>App: reading and issues
        App->>U: confirm screen, every value editable
        U->>App: save as a household food
    end
    Note over App,API: On refusal, truncation, limits or no key, the user types the label in.<br/>The API stores neither the photo nor the reading.
```

## State: app shell

What `MainLayout` shows.

```mermaid
stateDiagram-v2
    [*] --> Loading
    Loading --> SignIn : no saved session
    Loading --> SettingUp : session restored, no profile row yet
    Loading --> Tabs : session restored, onboarded
    SignIn --> SettingUp : code verified
    SettingUp --> Onboarding : profile synced
    Onboarding --> Tabs : saved
    SettingUp --> Tabs : profile synced, already onboarded
    Tabs --> SignIn : signed out, device cleared
    Tabs --> SignIn : refresh token refused, data kept

    state "Setting up this device" as SettingUp
    state "Today, Food, Train, Body, Plan" as Tabs
    state "Sign-in" as SignIn
```

The Today and Plan tabs are still placeholders (PLAN.md §3, step 4).

## State: a queued write

```mermaid
stateDiagram-v2
    [*] --> Queued : saved locally
    Queued --> Queued : network, auth or server failure
    Queued --> Accepted : server took it
    Queued --> Quarantined : permanent error
    Quarantined --> Accepted : retry accepted
    Quarantined --> Quarantined : retry refused
    Quarantined --> Discarded : user discards
    Queued --> Cleared : account switch or confirmed sign-out
    Quarantined --> Cleared : account switch or confirmed sign-out
    Accepted --> [*]
    Discarded --> [*]
    Cleared --> [*]
```
