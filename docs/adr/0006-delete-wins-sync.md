# ADR 0006: Deletes win over replayed inserts (server tombstones)

- **Status:** Accepted
- **Date:** 2026-12-06

## Context

Every synced write goes up through PostgREST with the user's own session (`Health360.LocalDb.PostgrestWriter`). PowerSync replays a locally inserted row as a PUT, which the writer sends as an upsert on the row's id, so a retried insert is harmless while the row exists.

A retry is not always harmless once the row has been deleted. If a device's upload reached the database but the device never heard back (a dropped connection, the app killed mid-upload), the write is still in its queue. Another device can sync the row and delete it before the retry arrives. The retry then inserted the row again under the same id, and it came back on every device. Retrying a quarantined insert from the failed-uploads screen did the same. This affects every synced user table (found in review of the saved-meals PR, #14).

Updates were already safe: an update of a deleted row matches nothing, and LocalDb quarantines it (PostgREST answers with no rows), while the row stays deleted.

## Decision

**A delete wins over any later insert of the same row.** The server enforces it, so it holds for every client version and for quarantine retries.

- Deleting a user's row leaves a tombstone in `private.deleted_rows`: table, id, the owning profile or household, and the time. Nothing else from the row is kept. An AFTER DELETE trigger writes it, so deletes through a cascade (a measurement group's measurements, a recipe's ingredients) leave tombstones too.
- A BEFORE INSERT trigger skips an insert whose id has a tombstone: it returns null, so the upsert succeeds with no row. The device sees a successful upload, nothing is quarantined, and its local copy goes when sync applies the server's state.
- The skip trigger runs first among the table's BEFORE INSERT triggers (its name starts with an underscore), so a canonicalizing trigger can't reject a replay's stale values before it is skipped.
- A retry that overlaps the delete is covered too: the skip trigger first locks any existing row with that id `FOR UPDATE` (the lock the upsert takes anyway), so an upsert waits for an uncommitted delete and then sees its tombstone, and concurrent upserts of one row queue rather than deadlock. It is a row lock, not an advisory lock, so a large cascaded delete takes no extra locks. Only a row with the new row's owner is locked, and only for a caller who may write that owner, so nobody can hold up another owner's row. A retry whose check ran before the row existed (it waited on an uncommitted insert of the same id that was then deleted) has nothing to lock; an AFTER INSERT trigger, `undo_deleted_insert`, reads afresh and deletes such a row when its id now has a tombstone. That costs one tombstone lookup per insert. `DeleteWinsConcurrencyTests` (server, `Category=Database`) runs these interleavings.
- The tombstone is honoured only for a caller who may write the new row's owner, and only when it was left by a row with that same owner (a replay carries the owner the row had). Another user's forged insert is still refused by RLS (42501) rather than reported as done, and an insert of someone else's deleted id under the caller's own owner goes ahead as for any unused id, so nobody learns that someone else's row was deleted. Tombstones are kept per owner, so if an id is reused under another owner and deleted again, each owner's replay is still recognised.
- **Derived ids are exempt.** Ids are UUIDv7 made on the client and never reused, so a tombstoned id can only be a replay. A UUIDv8 id is derived from a natural key (`metric_pins`, `personal_records`, `nutrition_targets`, `food_favorites`, `water_targets`, a household's copy of a catalogue food), and deleting and creating it again is how the app unpins and re-pins a metric, unmarks and re-marks a favorite, or recomputes a record. Those rows keep last-write-wins and get no tombstone. The exemption goes by the id's version on every tracked table; a client that sent a UUIDv8 id for an ordinary row would only opt its own row out.
- **System rows are exempt.** Rows with no owner (catalogue foods and system exercises, household_id null) belong to the importers.
- `private.track_deletes(table, owner_column, owner_kind)` attaches the three triggers. Every migration that adds a synced user table must call it; `supabase/tests/database/15_delete_wins.test.sql` fails CI for any table in the `powersync` publication, other than the G reference tables, that lacks them.

The client needs no change. The two-device test `ARetriedInsertDoesNotBringBackARowAnotherDeviceDeleted` reproduces the lost acknowledgement and checks the row stays deleted on both devices.

## Alternatives considered

- **Soft deletes (a `deleted_at` column on every table).** Every query, policy, sync stream and index would have to filter deleted rows, and the deleted health data would stay in the database and on devices. Rejected.
- **Last-write-wins by timestamp.** Needs comparable clocks across devices and an `updated_at` on every row that the server doesn't overwrite. The tables don't have that, and a replay carries the same data as the original insert, so there is nothing newer to compare.
- **A client-side check before each PUT.** Every client version would need it, it adds a round trip to every insert, and it still races with a delete on another device.

## Consequences

- Tombstones are kept indefinitely for now, since a device can stay offline for any length of time. They are small: a table name, two uuids and a time per deleted row. Pruning, if their number ever matters, must keep each one longer than any client stays offline.
- An id that was deleted can never be inserted again with the same owner by a signed-in user. That is only a limit for derived ids, which are exempt.
- A replay of the caller's own deleted row is skipped even if the table's insert policy would refuse its other values (say, a grant naming a household the caller has since left): it returns success with no change instead of 42501. Nothing is written and nothing about anyone else's data is revealed. Repeating every table's insert policy in the trigger would have to track each policy change. Revisit if a client ever relies on that error.
- Children of a deleted parent that a device creates offline still fail their foreign key and are quarantined, as before; they do not bring the parent back.
- Rows with derived ids still follow last-write-wins, so a replayed pin can come back after an unpin. That is the trade for being able to pin again.
