-- Saved meals (20261206000003) merged after delete-wins (20261206000001), so its tables are tracked here (ADR 0006).
select private.track_deletes('public.saved_meals', 'profile_id', 'profile');
select private.track_deletes('public.saved_meal_items', 'profile_id', 'profile');
