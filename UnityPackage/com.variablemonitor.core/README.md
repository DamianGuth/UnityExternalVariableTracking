# External Variable Monitor

Read-only Unity variable inspection in a local browser. Supports Unity 2022.3+, with **Editor Play mode** as the initial target. No viewer window needs to stay open inside Unity.

## Quick start in this project

1. Start the server from the project root using Node.js 22 or newer:

   ```sh
   node Tools/VariableMonitorViewer/server.mjs
   ```

2. Open **http://127.0.0.1:8787**. Use this exact loopback address, not `localhost` (the server validates Host/Origin).
3. Let Unity import the embedded package and finish compiling.
4. Attach `Assets/MonitorTestScript.cs` to a GameObject in the sample scene. The script is annotated, but the scene has deliberately not been modified.
5. Enter Play mode. Expand **Example List** and **Example Dictionary**. Change `MonitorMe` or list entries in the Inspector and watch the browser update. Private dictionaries are monitored even though Unity does not serialize/display them in the Inspector.

No `npm install` is required. If `node` is missing on Fedora, install a supported Node.js package through your normal package manager. Monitoring continues to retry if the server starts after Unity.

During implementation, a temporary Node.js runtime was downloaded with permission to `Temp/VariableMonitorValidation/`. Until Unity clears `Temp`, you can also start the viewer with:

```sh
Temp/VariableMonitorValidation/node-v22.24.0-linux-x64/bin/node Tools/VariableMonitorViewer/server.mjs
```

That temporary runtime is not part of the portable package and should not be committed or relied on long-term.

## Annotating your code

```csharp
using System.Collections.Generic;
using UnityEngine;
using VariableMonitor;

public class Player : MonoBehaviour
{
    [Monitor] public float health = 100;
    [Monitor("Inventory")] private Dictionary<string, int> inventory = new Dictionary<string, int>();
    [Monitor] private List<int> scores = new List<int>();
    [Monitor("Item Types")] public int ItemCount => inventory.Count;
}
```

- Works on public/private instance fields, inherited fields, and explicitly annotated readable properties. Static members and indexers are ignored.
- Getters execute on Unity's main thread. Use cheap, side-effect-free getters; the monitor cannot interrupt a blocking getter or arbitrary custom iterator.
- MonoBehaviours are discovered on live scene GameObjects; no per-object monitor component is needed. Inactive GameObjects and disabled components are included. Ordinary C# instances can be explicitly registered without any GameObject (below).
- New components are discovered approximately every two seconds; destroyed components disappear on the next sample. Scene changes trigger rediscovery.
- Sampling defaults to 500 ms of real time, so `Time.timeScale = 0` does not stop it. Pausing the Editor does stop it.
- The viewer follows a new Play session for the currently selected project automatically. Older sessions remain available in the session selector until evicted.
- Click **☆** beside a value in the browser to favorite it. **Favorites only** filters to pins (and their ancestor paths); **Clear favorites** removes all saved pins. Favorites are saved locally in the browser, never in the game or on the server. See the [viewer README](../../Tools/VariableMonitorViewer/README.md) for identity and collection-position limitations.

## Registering ordinary C# objects (v0.2.0)

No `MonoBehaviour`, GameObject reference, or `[Serializable]` is required. Register an instance once, then annotate each root member you want to monitor:

```csharp
using System.Collections.Generic;
using VariableMonitor;

public sealed class WorkerState
{
    [Monitor] public string Status = "Starting";
    [Monitor] public int Progress;
    [Monitor] private List<int> results = new List<int>();
}
```

From your existing service, worker setup, or other application code:

```csharp
var state = new WorkerState();
var monitoring = MonitorRegistry.Register(state, "Worker 1");

// The instance's annotated fields/properties are sampled automatically.
// Your application must retain state for as long as it needs the instance.

// When this monitoring view is no longer needed:
monitoring.Dispose();
// Alternatively: MonitorRegistry.Unregister(state); // removes all views of this instance
```

- The website shows these instances under **Registered Objects**, using the supplied name (or the class name if omitted). Search, favorites, Lists, Dictionaries, nested values, and existing limits all work as before.
- `Register`, `Unregister`, `Clear`, and handle disposal are thread-safe and call no Unity APIs. Register **after construction/initialization**; publishing `this` from a base constructor can expose a partially initialized object.
- Registration holds a **weak reference**, including when you keep the handle. Your application must keep its own reference to the instance. Dead instances are pruned on sampling; disposing removes a view deterministically.
- Multiple registrations, including multiple views of the same instance, get independent IDs. Disposing one does not remove another. `Unregister(state)` removes every direct view of that exact instance, using reference identity.
- Give instances consistent, unique names if you want browser favorites to follow them across Play runs. Same-name/same-type registrations use the viewer's session-specific identity fallback.
- Only `[Monitor]` members are exposed at the registered root. Nested ordinary data follows the existing rule: public fields plus explicitly annotated private fields/properties.
- Registration does **not** make arbitrary concurrent reads safe. Sampling, including opted-in getters, happens on Unity's main thread. A List/Dictionary mutated by another thread must not be directly inspected without an appropriate synchronization design. Getter exceptions are reported but are not a substitute for synchronization, and blocking getters cannot be interrupted.

### Recommended for mutable worker-owned data: publish detached snapshots

For worker-owned collections, let the worker copy its data at a safe point and publish a complete snapshot. The registry swaps the reference atomically and never reflects the live worker object on the publishing thread.

```csharp
public sealed class WorkerView
{
    [Monitor] public int Progress;
    [Monitor] public Dictionary<string, int> Inventory;
}

// Create this once and keep it for the desired monitoring lifetime:
var monitoring = MonitorRegistry.RegisterSnapshot("Import Worker");

// On the owning worker, after updating its state:
monitoring.TryPublishSnapshot(new WorkerView
{
    Progress = progress,
    Inventory = new Dictionary<string, int>(workerOwnedInventory)
});

// Later, when no more samples are needed:
monitoring.Dispose();
```

The snippet's `progress` and `workerOwnedInventory` represent your worker's existing state. If other threads also mutate that state, copy it under your application's synchronization. **After publication, do not mutate the snapshot or any mutable object reachable from it.** Shallow collection copies are insufficient when their values contain mutable shared objects; detach those nested values too.

Only the **latest** snapshot is retained, strongly, until replaced, cleared with `PublishSnapshot(null)`, or disposed. Nothing is queued and no history is recorded. Publish at a useful debugging cadence (typically 500 ms), not necessarily on every worker iteration. If a short-lived registration is disposed before the next sample, it might never appear in the viewer; keep it alive longer if you want to inspect a completed result.

`PublishSnapshot` throws `ObjectDisposedException` if the handle was disposed/cleared. `TryPublishSnapshot` returns false instead, which is useful when worker shutdown races Play-mode cleanup. Both reject use on a direct `Register` handle with `InvalidOperationException`. `MonitorRegistry.Clear()` removes all registrations and releases published snapshots.

### Play-mode lifecycle and limits

Register each Play run, after Unity's subsystem-registration reset (for example during normal runtime startup or when starting a worker). Play exit and script reload clear registrations even with domain reload disabled. Recreate registrations after reload/restart; do not retain handles from an earlier run. The monitor does not create, stop, or join your worker threads—your application remains responsible for their lifecycle.

`maxRegisteredObjects` defaults to 256 sampled registrations, separate from `maxComponents`. Both share a 1,024-object protocol cap and the same node/depth/payload budgets; scene components are sampled first. Limit omissions are shown in the viewer status. The registry accepts at most 4,096 live registrations, pruning dead entries before rejecting excess registrations. These bounds prevent unbounded debugging overhead; annotate as many members as needed within your configured sampling budget.

## Values and collections

- Lists/arrays/enumerables display indexed children. Standard `Dictionary<TKey, TValue>` and other `IDictionary` implementations display explicit **Key** and **Value** children for every entry; keys are not forced to strings.
- Nested ordinary classes expose public fields and explicitly annotated members only. Arbitrary nested getters and private implementation details are not automatically exposed.
- Unity object references show their name, type, and instance ID, not their native object graph. To monitor fields on a referenced component, annotate those fields on that component.
- Vectors, quaternions, and colors expose their public coordinate/channel fields.
- Scalars are tagged strings in the protocol, preserving large integers and non-finite floats. Values are read-only.
- Cycles, depth/collection/string/node limits, and inspection exceptions produce visible markers. If the encoded payload exceeds its byte limit, a status-only snapshot is sent; lower the collection/depth/component settings to restore useful data.
- Expansion identity for list elements and dictionary entries is positional. Reordering entries may move expansion state or highlight multiple changed values; no persistent collection-element identity is claimed.

## Settings

Choose **Tools → Variable Monitor → Create or Select Settings**. This creates a project-local `Assets/Resources/VariableMonitorSettings.asset` only when requested. Without an asset, defaults are used.

Settings are cloned at Play entry; restart Play mode after changing settings. Keep the asset's Resources name `VariableMonitorSettings` and avoid duplicate assets with that Resources path.

**Max Depth supports 1–64** (default 4). After upgrading from v0.2.0 or earlier, update and restart the viewer server too: it now accepts up to 128 protocol-node levels, accounting for extra Dictionary entry containers. Snapshot JSON is encoded directly from the bounded protocol DTOs rather than relying on Unity's general serialization depth behavior. Deeper inspection still respects cycle detection, collection, node, and payload limits and may cost more main-thread time.

Defaults: 500 ms sample interval, two-second discovery interval, depth 4, 100 collection entries, 2,048-character strings, 4,000 value nodes, 256 monitored components plus 256 registered objects (shared 1,024-object protocol cap), 512 KiB upload limit, two-second request timeout.

The monitor allows one request in flight, skips intermediate samples during uploads, and backs off up to ten seconds on errors. It logs at most one warning per 30 seconds. Network activity never synchronously waits on the game thread; discovery, reflection, JSON encoding, and value capture still cost main-thread time.

To change the port, set `PORT` when starting the viewer and update the settings endpoint to match:

```sh
PORT=8788 node Tools/VariableMonitorViewer/server.mjs
```

## Porting to another project

1. Copy `Packages/com.variablemonitor.core/` into the other project's `Packages/` folder, or store it separately and install with Package Manager → **Add package from disk** → its `package.json`.
2. Copy `Tools/VariableMonitorViewer/` anywhere convenient. It is independent of the Unity project and has no npm runtime dependencies.
3. Add `using VariableMonitor;` and `[Monitor]` to your scripts. If you use custom assembly definitions, add a reference to `VariableMonitor.Runtime`.
4. Optionally create project-local settings. No scene singleton or project-specific path is required.
5. For a Git UPM installation, place this package in a Git repository and install its URL (with `?path=` if the package is in a subdirectory).

Keep Unity-generated `.meta` files with the package when distributing it. The package does not depend on the example script or viewer location.

## Tests

Viewer/server:

```sh
cd Tools/VariableMonitorViewer
node --test
```

Unity: open **Window → General → Test Runner → EditMode**, then run `VariableMonitor.Tests`. This project lists `com.variablemonitor.core` under `testables` in `Packages/manifest.json`; add the same entry in another project if you want its package tests to appear. The Unity Test Framework is already present through this project's development feature.

Also manually check Play mode with domain reload both enabled and disabled, scene transitions, dynamic objects, `timeScale = 0`, Editor pause, server restarts, and a second clean project. Those checks require Unity and are not substitutes for the EditMode serializer tests.

## Boundaries

- The server listens only on `127.0.0.1`. It validates Host/Origin, requires JSON uploads, rejects unsupported/malformed snapshots, caps payloads at 1 MiB, and uses no permissive CORS.
- It keeps only the latest snapshot per session in memory (up to 32 sessions, evicted after 30 minutes without updates). Browser tabs reconnect with current data, not recorded history. Restarting the server clears everything.
- It caps viewer connections, uploads, and slow-client buffering. Values are rendered with `textContent`, never as executable HTML; there are no CDN dependencies.
- This is a local development tool, not an authentication boundary against other local processes. Do not monitor secrets or expose it via port forwarding/reverse proxies.
- Builds are disabled by default; release builds never bootstrap the monitor. Development builds are opt-in and not yet validated. IL2CPP stripping, platform HTTP policy, and non-desktop networking require additional testing. `127.0.0.1` refers to the device running the game, not a separate development computer.
- No remote writes, history, charts, static-member monitoring, ScriptableObject auto-discovery, WebGL support, or remote access in this version.
