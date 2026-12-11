import Foundation
import Darwin

struct SavedTransfer: Codable {
    let id: UUID
    let folder: URL
    let video: Video
    let qualityKey: String
    var restartRequired = false
    var interruption: String?
    var save: SaveCheckpoint?

    var url: String { "https://www.youtube.com/watch?v=" + video.id }
    var stage: URL {
        folder.appendingPathComponent(".youtube-download-\(id.uuidString)", isDirectory: true)
    }
    var quality: Quality? {
        video.options.first { $0.key == qualityKey }
    }

    func mediaFiles() throws -> [(url: URL, bytes: Int)] {
        try validateStage()
        let keys: Set<URLResourceKey> = [.isRegularFileKey, .isSymbolicLinkKey, .fileSizeKey]
        return try FileManager.default.contentsOfDirectory(at: stage, includingPropertiesForKeys: Array(keys)).compactMap { file in
            let filename = file.lastPathComponent
            guard filename.hasPrefix("source."), !filename.contains(".temp."), !filename.contains("-Frag") else { return nil }
            let ext = file.pathExtension == "part" ? file.deletingPathExtension().pathExtension : file.pathExtension
            guard ["mp4", "m4a", "webm", "mkv", "mp3", "aac", "ogg", "opus", "mka"].contains(ext) else { return nil }
            let values = try file.resourceValues(forKeys: keys)
            guard values.isRegularFile == true, values.isSymbolicLink != true, let bytes = values.fileSize, bytes > 0 else {
                return nil
            }
            return (file, bytes)
        }
    }

    func validateStage() throws {
        let values = try stage.resourceValues(forKeys: [.isDirectoryKey, .isSymbolicLinkKey])
        guard values.isDirectory == true, values.isSymbolicLink != true else {
            throw DownloadFailure("The saved download folder is unavailable.")
        }
    }

    func savedBytes() -> Double {
        (try? mediaFiles().reduce(0) { $0 + Double($1.bytes) }) ?? 0
    }
}

struct FileIdentity: Codable, Equatable {
    let device: Int32
    let inode: UInt64

    init?(_ url: URL) {
        var info = stat()
        guard lstat(url.path, &info) == 0, info.st_mode & S_IFMT == S_IFREG else { return nil }
        device = info.st_dev
        inode = info.st_ino
    }
}

struct SaveCheckpoint: Codable {
    let sourceName: String
    let targetName: String
    let identity: FileIdentity

    func source(in directory: URL) -> URL? { file(sourceName, in: directory) }
    func target(in directory: URL) -> URL? { file(targetName, in: directory) }

    private func file(_ name: String, in directory: URL) -> URL? {
        guard !name.isEmpty, name != ".", name != "..", !name.contains("/") else { return nil }
        return directory.appendingPathComponent(name, isDirectory: false)
    }
}

final class ResumeStore {
    private let fm = FileManager.default
    private let manifest: URL
    // The engine inherits this descriptor so a surviving process still holds the lock.
    let lock: FileHandle

    init(directory: URL) throws {
        try fm.createDirectory(at: directory, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
        manifest = directory.appendingPathComponent("interrupted-download.json")
        let lockFile = directory.appendingPathComponent("download.lock")
        let descriptor = open(lockFile.path, O_RDWR | O_CREAT | O_NOFOLLOW, 0o600)
        guard descriptor >= 0 else { throw DownloadFailure("Couldn’t open the download recovery folder.") }
        guard flock(descriptor, LOCK_EX | LOCK_NB) == 0 else {
            close(descriptor)
            throw DownloadFailure("Another Downloader process is still running. Reopen this window when it finishes.")
        }
        lock = FileHandle(fileDescriptor: descriptor, closeOnDealloc: true)
    }

    func load() throws -> SavedTransfer? {
        let data: Data
        do { data = try Data(contentsOf: manifest) }
        catch CocoaError.fileReadNoSuchFile { return nil }
        let record = try JSONDecoder().decode(SavedTransfer.self, from: data)
        guard record.folder.isFileURL, record.video.id.range(of: #"^[A-Za-z0-9_-]{11}$"#, options: .regularExpression) != nil,
              let quality = record.quality, ["mp4", "webm", "mkv"].contains(quality.ext),
              !quality.tracks.isEmpty, quality.tracks.allSatisfy({
                  $0.format_id.range(of: #"^[A-Za-z0-9._-]+$"#, options: .regularExpression) != nil
              }) else { throw DownloadFailure("The saved download record couldn’t be read.") }
        return record
    }

    func write(_ record: SavedTransfer) throws {
        try JSONEncoder().encode(record).write(to: manifest, options: .atomic)
    }

    func clear(_ record: SavedTransfer) throws {
        try removeIfPresent(record.stage)
        try removeIfPresent(manifest)
    }

    private func removeIfPresent(_ url: URL) throws {
        do { try fm.removeItem(at: url) }
        catch CocoaError.fileNoSuchFile { }
        catch CocoaError.fileReadNoSuchFile { }
    }
}
