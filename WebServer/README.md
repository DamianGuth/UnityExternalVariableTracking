# Local browser viewer

Requires **Node.js 22+**; no dependencies to install.

From this directory:

```sh
node server.mjs
```

Open **http://127.0.0.1:8787** and enter Play mode in a Unity project using the monitor package. Keep this process running while inspecting values.

Ordinary C# instances registered through `MonitorRegistry.Register(...)` and published snapshot streams appear under **Registered Objects**. They use the same search, live updates, and favorites as scene components. No website/server upgrade is needed for the v0.2.0 registry protocol; see the Unity package README for registration and worker-thread safety examples.

For **v0.2.1 depth settings above 10**, use the updated `server.mjs` and restart the server. It accepts up to 128 protocol-node levels for the package's maximum 64 traversal levels (Dictionary entry containers add nesting). The existing payload, value-count, and cycle/traversal safeguards still apply.

## Favorites

- Click **☆** beside any variable or nested value to pin it; click **★** to unpin it.
- **Favorites only** hides unrelated values, keeps the ancestor path to nested pins, and works together with search. Pinning a collection/object includes its contents in this view.
- **Clear favorites** removes every saved pin, across all projects, in this browser for this viewer address.
- Pins are saved in browser local storage, not on the server. They survive refreshes and server restarts. If browser storage is blocked, pins still work until you reload the page.
- Pins normally follow new Play sessions using the project name, scene name, hierarchy path, component type, and member path. Renaming or moving objects/members may require repinning. If multiple components share the same scene/path/type, their pins are session-specific to avoid selecting the wrong instance.
- Collection entry pins are positional, like the existing collection expansion state. Reordering a List or Dictionary may make an entry pin point at a different item; pin the whole collection if you want to follow all its contents.
- Values themselves are never saved in browser storage. Changing browser profiles or the viewer port gives a separate set of favorites.

Refresh an already-open viewer page after updating its website files; this feature does not require changes to the Unity package or a server restart.

## Tests

```sh
node --test
```

Use `PORT=8788 node server.mjs` for a different port, and change the Unity settings endpoint accordingly. Always use `127.0.0.1`, not `localhost`.

See [`../../Packages/com.variablemonitor.core/README.md`](../../Packages/com.variablemonitor.core/README.md) for annotation examples, configuration, portability, data limits, and security boundaries.
