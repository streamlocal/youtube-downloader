import Foundation

let fm = FileManager.default
let root = URL(fileURLWithPath: CommandLine.arguments[1], isDirectory: true)
let folder = root.appendingPathComponent("downloads", isDirectory: true)
let recovery = root.appendingPathComponent("recovery", isDirectory: true)
try fm.createDirectory(at: folder, withIntermediateDirectories: true)
let store = try ResumeStore(directory: recovery)
do {
    _ = try ResumeStore(directory: recovery)
    fatalError("Second writer acquired the lock")
} catch is DownloadFailure { }
let fixture = Data("""
    {"id":"aqz-KE-bpKQ","title":"Resume checkpoint","duration":30,"formats":[{"format_id":"18","height":360,"vcodec":"avc1","acodec":"mp4a","ext":"mp4","protocol":"https","filesize":30}]}
    """.utf8)
let video = try Video(metadata: JSONDecoder().decode(Metadata.self, from: fixture))
let record = SavedTransfer(id: UUID(), folder: folder, video: video, qualityKey: video.defaultKey)
try store.write(record)
try fm.createDirectory(at: record.stage, withIntermediateDirectories: false)
let source = record.stage.appendingPathComponent("source.mp4")
try Data("test media bytes".utf8).write(to: source)
let existing = folder.appendingPathComponent("Resume checkpoint [aqz-KE-bpKQ].mp4")
try Data("existing user file".utf8).write(to: existing)
let job = TransferJob(record: record, quality: record.quality!, resuming: false)
job.finalPath = source.path
let saved = try job.save(using: store)
let savedRecord = try store.load()!
let recovered = TransferJob(record: savedRecord, quality: savedRecord.quality!, resuming: true)
let verified = try recovered.save(using: store)
let oldBytes = try Data(contentsOf: existing)
let newBytes = try Data(contentsOf: saved)
let movieCount = try fm.contentsOfDirectory(atPath: folder.path).filter { $0.hasSuffix(".mp4") }.count
assert(verified == saved)
assert(oldBytes == Data("existing user file".utf8))
assert(newBytes == Data("test media bytes".utf8))
assert(movieCount == 2)
try store.clear(savedRecord)
let cleared = try store.load()
assert(cleared == nil && !fm.fileExists(atPath: record.stage.path))
print("PASS: one writer, no overwrite, idempotent recovery after final move, cleanup")
