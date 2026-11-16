-- Migration: 20261115_RepairStreamVersionDrift
-- Purpose : Reparar streams cuyo contador event_streams.version quedó por debajo del último evento guardado
--           (datos escritos por pruebas E2E antiguas con expectedVersion incorrecto). Con esa deriva,
--           cualquier escritura nueva falla con "Expected version N, but found N-1".
--           Invariante: event_streams.version = MAX(stored_events.version) del stream.
--
-- Idempotente: solo toca streams con deriva. No modifica stored_events.
-- Verificación previa:
--   SELECT s.stream_id, s.version, m.mx FROM event_streams s
--   JOIN (SELECT stream_id, MAX(version) mx FROM stored_events GROUP BY 1) m USING (stream_id)
--   WHERE s.version <> m.mx;
-- Rollback: no aplica (el valor anterior era incorrecto).

UPDATE event_streams s
SET version = m.mx, updated_at = NOW()
FROM (SELECT stream_id, MAX(version) AS mx FROM stored_events GROUP BY stream_id) m
WHERE m.stream_id = s.stream_id
  AND s.version < m.mx;
