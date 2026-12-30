# Changelog

## 0.2.1

- Raised configurable Max Depth from 10 to 64; default remains 4.
- Updated viewer validation to accept 128 wire levels, including Dictionary entry containers.
- Added a fixed-DTO JSON encoder so deep snapshots do not depend on Unity's general serialization depth behavior, without adding dependencies.
- Added depth, JSON encoding, server-boundary, and deep-viewer/favorites tests. Existing node, payload, and cycle safeguards remain in place.

## 0.2.0

- Added thread-safe explicit registration of ordinary C# instances via `MonitorRegistry.Register`, without a GameObject reference.
- Added weak target ownership, disposable handles, `Unregister`, `Clear`, and Play/reload cleanup.
- Added detached snapshot streams via `RegisterSnapshot`, `PublishSnapshot`, and `TryPublishSnapshot` for worker-owned data.
- Registered objects use the existing bounded value reader and protocol and appear under Registered Objects in the viewer.
- Added registered-object settings, capacity limits, registry concurrency/lifetime tests, collector tests, and viewer/server compatibility tests.

## 0.1.0

- Initial attribute-based MonoBehaviour inspection, bounded nested values and collections, local HTTP/SSE viewer, and browser favorites.
