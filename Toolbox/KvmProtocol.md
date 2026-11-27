# KVM protocol v1 / master-side extension boundary

Keep version 1 stable when updating shortcut recognition or master target selection. Slaves do not receive or parse shortcut definitions, target lists or current device indexes.

- KvmShortcut.cs: master-only hotkey preferences/recognition; fixed Ctrl+Tab plus configurable toggle.
- KvmMasterControl.cs: master-only acquire/release acknowledgement state machine and 0..N ordered selection.
- KvmService.cs: local lifecycle, authenticated peer connections and notices.
- KvmInput.cs: master capture and slave input sink. Destination changes run on the capture thread; migrated keys retain scan/extended identity.
- KvmProtocol.cs / KvmTransport.cs: stable data contract and encrypted transport.

TLS 1.2/1.3 server authentication pins the SHA-256 certificate fingerprint contained in the pairing code. Client hello is one byte version (1) followed by 32-byte token. Reply byte is 1 accepted, 0 incorrect token, 3 unsupported version. Only one authenticated master is attached to a slave.

After authentication, each message is 4-byte big-endian UTF-8 JSON length followed by that JSON, maximum 2048 bytes, maximum JSON depth 4. Message fields: Type (string), Input (object or null). Commands: master sends acquire/release/input; slave replies acquired/released; either side sends ping. Repeated acquire/release are idempotent. No shortcut or target-index field is transmitted.

Input fields: Kind, Code, Scan, Flags, X, Y, Data (integers). Kind 1 keyboard: Code is VK, Scan is physical scan code, Flags bit 0 extended / bit 1 key-up. Kind 2 relative mouse: X/Y deltas. Kind 3 mouse: Code 1 left, 2 right, 3 middle, 4 X1, 5 X2, 6 vertical wheel, 7 horizontal wheel; Flags bit 1 button-up, Data signed wheel delta. Other fields are zero. Values are bounded and validated before injection.

Each side sends ping every second. A receive or handler that fails to complete within four seconds disconnects and releases all injected keys/buttons. A control acknowledgement has a three-second master deadline. The old slave must acknowledge release before acquiring the next; unexpected late acquired replies cause a release. A local-return request cancels a queued next target.

Installers contain no pairing configuration. Settings and TLS PFX use Windows CurrentUser DPAPI. Preserve v1 semantics to update master hotkeys independently of installed slaves.

1.5.2 keeps wire protocol v1. A slave may send the existing released reply when input becomes unavailable or an acquire cannot be honored. New masters cancel pending acquisition or active routing on that reply while retaining TLS; older masters still support the normal acquire/release flow. Master shortcut definitions are still never sent to slaves.

Optional secure input is local to the slave: a protected LocalSystem service supervises a worker in the configured owner’s active console session. The app and worker mutually verify local pipe identities. The worker selects the input desktop on a dedicated thread and releases held input before crossing desktop boundaries or closing. Each control cycle uses one input backend; reconnect discards queued old input. This adds no network endpoint or stored password.
