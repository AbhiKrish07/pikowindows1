// Runs the Mac app's own PocketCore on made-up data, to prove the C# port agrees with it.
// Usage: compat make <dir> | compat verify <dir>      (never point it at real data)
import Foundation

let args = CommandLine.arguments
let dir = URL(fileURLWithPath: args[2])
let vaultDir = dir.appendingPathComponent("vault")

if args[1] == "make" {
    let store = Store(directory: dir)
    var note = Item(kind: .note, text: "Trip: a/b?\n☐ pack @2026-12-20 09:30\n    socks\n[[Other]] #travel ünï 🎒")
    note.folder = "Plans"; note.pinned = true
    store.add(note)
    store.add(Item(kind: .note, text: "Other\n| a | b |\n| --- | --- |\n| 1 \\| 2 | |"))
    store.add(Item(kind: .reminder, text: "call", due: Date(timeIntervalSinceReferenceDate: 800000000.25)))
    store.add(Item(kind: .link, text: "https://example.com/x"))
    store.add(Item.file(URL(fileURLWithPath: "/bin/ls")))
    Vault(root: vaultDir).sync(store)

    let id = UUID(uuidString: "6F9619FF-8B86-D011-B42D-00C04FC964FF")!
    let due = Date(timeIntervalSince1970: 1_790_000_000)
    var wavs: [String: String] = [:]
    for pack in SoundPack.allCases where pack != .off {
        for (name, event) in [("Key", SoundEvent.key), ("Release", .release), ("Click", .click)] {
            wavs["\(pack.rawValue).\(name)"] = SoundSynth.wav(pack, event, variant: 3).base64EncodedString()
        }
    }
    let titles = ["a/b:c*d?e\"f<g>h|i#j^k[l]m", "  .hidden ", "", String(repeating: "é", count: 90)]
    let songs = ["Song - 2011 Remaster", "Song (feat. Someone)", "Anti-Hero", "Beautiful Day [Live]"]
    let out: [String: Any] = [
        "identifier": Due.identifier(note: id, text: "pack bags é", due: due).uuidString,
        "fileNames": titles.map { [$0, Vault.fileName($0)] },
        "keys": [["A/B", "../c é", LRC.key(artist: "A/B", title: "../c é")]],
        "cleaned": songs.map { [$0, LRC.cleanTitle($0)] },
        "syllables": ["love", "little", "beautiful", "rhythm", "café"].map { [$0, LRC.syllables($0)] },
        "preview": Wiki.preview(store.items.last!.body),
        "wavs": wavs,
    ]
    try JSONSerialization.data(withJSONObject: out, options: [.sortedKeys]).write(to: dir.appendingPathComponent("values.json"))
    print("made")
} else {
    // The pocket and vault in <dir> were rewritten by the C# code; the Mac code must read them unchanged.
    let store = Store(directory: dir)
    precondition(store.lastError == nil, store.lastError ?? "")
    let before = store.items
    Vault(root: vaultDir).sync(store)
    precondition(store.items == before, "Mac sync changed pages after a Windows sync")
    let added = store.items.first { $0.text.hasPrefix("From Windows") }
    precondition(added?.folder == "Plans" && added?.due == nil, "Windows page missing")
    let call = store.items.first { $0.kind == .reminder }
    precondition(call?.due == Date(timeIntervalSinceReferenceDate: 800000000.25), "due moved")
    print("Mac code accepts the Windows files: \(store.items.count) items")
}
