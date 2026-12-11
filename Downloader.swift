import Foundation
import Security
import Darwin

struct FileFormat: Codable {
    let format_id: String
    let width: Int?
    let height: Int?
    let fps: Double?
    let ext: String?
    let vcodec: String?
    let acodec: String?
    let protocolName: String?
    let filesize: Int64?
    let filesize_approx: Int64?
    let duration: Double?
    let abr: Double?
    let vbr: Double?
    let tbr: Double?
    let has_drm: Bool?

    private enum CodingKeys: String, CodingKey {
        case format_id, width, height, fps, ext, vcodec, acodec, filesize, filesize_approx, duration, abr, vbr, tbr, has_drm
        case protocolName = "protocol"
    }

    func estimatedSize(videoDuration: Double?) -> FileSizeEstimate? {
        if let filesize, filesize > 0 { return FileSizeEstimate(bytes: filesize, isApproximate: false) }
        if let filesize_approx, filesize_approx > 0 {
            return FileSizeEstimate(bytes: filesize_approx, isApproximate: true)
        }
        guard let seconds = [duration, videoDuration].compactMap({ $0 }).first(where: { $0.isFinite && $0 > 0 }) else {
            return nil
        }

        let bitrate: Double
        if let tbr, tbr > 0 {
            bitrate = tbr
        } else {
            guard let audioRate = hasAudio ? abr : 0, !hasAudio || audioRate > 0,
                  let videoRate = hasVideo ? vbr : 0, !hasVideo || videoRate > 0 else { return nil }
            bitrate = audioRate + videoRate
        }
        // The extractor reports kilobits per second.
        guard let bytes = Int64(exactly: (bitrate * seconds * 125).rounded()), bytes > 0 else { return nil }
        return FileSizeEstimate(bytes: bytes, isApproximate: true)
    }

    var resolution: Int? {
        guard let height, height > 0 else { return nil }
        return min(width ?? height, height)
    }
    var hasVideo: Bool { vcodec != nil && vcodec != "none" }
    var hasAudio: Bool { acodec != nil && acodec != "none" }
    var direct: Bool { protocolName == "https" || protocolName == "http" }
    var isCompatible: Bool { vcodec?.hasPrefix("avc1") == true || vcodec?.hasPrefix("h264") == true }
    var isAAC: Bool { acodec?.hasPrefix("mp4a") == true || acodec == "aac" }
}

struct FileSizeEstimate: Codable {
    let bytes: Int64
    let isApproximate: Bool

    static func combined(_ tracks: [FileFormat], duration: Double?) -> FileSizeEstimate? {
        var bytes: Int64 = 0
        var isApproximate = tracks.count > 1
        for track in tracks {
            guard let size = track.estimatedSize(videoDuration: duration) else { return nil }
            let sum = bytes.addingReportingOverflow(size.bytes)
            guard !sum.overflow else { return nil }
            bytes = sum.partialValue
            isApproximate = isApproximate || size.isApproximate
        }
        return bytes > 0 ? FileSizeEstimate(bytes: bytes, isApproximate: isApproximate) : nil
    }
}

struct Quality: Codable {
    let key: String
    let height: Int
    let fps: Int
    let ext: String
    let size: FileSizeEstimate?
    let tracks: [FileFormat]
}

struct Video: Codable {
    let id: String
    let title: String
    let author: String
    let duration: Double?
    let thumbnail: String
    let options: [Quality]
    let defaultKey: String

    init(metadata: Metadata) throws {
        if metadata.is_live == true || metadata.live_status == "is_upcoming" {
            throw DownloadFailure("Choose a recorded video. Live streams can be downloaded after the recording is available.")
        }
        let formats = metadata.formats.filter {
            $0.has_drm != true && $0.format_id.range(of: #"^[A-Za-z0-9._-]+$"#, options: .regularExpression) != nil
        }
        let audio = formats.filter { !$0.hasVideo && $0.hasAudio && !$0.format_id.hasSuffix("-drc") }
        func bestAudio(matching matches: (FileFormat) -> Bool) -> FileFormat? {
            audio.filter(matches).max { left, right in
                if left.direct != right.direct { return !left.direct }
                return (left.abr ?? left.tbr ?? 0) < (right.abr ?? right.tbr ?? 0)
            }
        }
        let aac = bestAudio { $0.ext == "m4a" && $0.isAAC }
        let opus = bestAudio { $0.ext == "webm" && $0.acodec == "opus" }
        let fallback = bestAudio { _ in true }

        struct Candidate {
            let video: FileFormat
            let audio: FileFormat?
            let ext: String
            var fps: Int { Int((video.fps ?? 0).rounded()) }
            var directlyDownloadable: Bool { video.direct && (audio?.direct ?? true) }
            var compatible: Bool { ext == "mp4" && video.isCompatible }
        }
        let candidates = formats.compactMap { video -> Candidate? in
            guard video.hasVideo, let resolution = video.resolution, resolution > 0 else { return nil }
            guard let ext = video.ext, ["mp4", "webm", "mkv"].contains(ext) else { return nil }
            if video.hasAudio {
                return Candidate(video: video, audio: nil, ext: ext)
            }
            if ext == "mp4", video.isCompatible, let aac {
                return Candidate(video: video, audio: aac, ext: "mp4")
            }
            if ext == "webm", let opus {
                return Candidate(video: video, audio: opus, ext: "webm")
            }
            if ext == "mp4", let aac {
                return Candidate(video: video, audio: aac, ext: "mp4")
            }
            guard let fallback else { return nil }
            return Candidate(video: video, audio: fallback, ext: "mkv")
        }
        let byHeight = Dictionary(grouping: candidates) { $0.video.resolution ?? 0 }
        let selectedOptions = byHeight.keys.sorted(by: >).compactMap { height -> Quality? in
            let best = byHeight[height]?.max { left, right in
                if left.directlyDownloadable != right.directlyDownloadable { return !left.directlyDownloadable }
                if left.fps != right.fps { return left.fps < right.fps }
                if left.compatible != right.compatible { return !left.compatible }
                return (left.video.tbr ?? 0) < (right.video.tbr ?? 0)
            }
            guard let best else { return nil }
            let tracks = [best.video, best.audio].compactMap { $0 }
            return Quality(key: String(height), height: height, fps: best.fps, ext: best.ext,
                           size: FileSizeEstimate.combined(tracks, duration: metadata.duration), tracks: tracks)
        }
        guard let defaultQuality = selectedOptions.first(where: { $0.height <= 1080 }) ?? selectedOptions.last else {
            throw DownloadFailure("YouTube returned no downloadable video qualities for this link.")
        }

        id = metadata.id
        title = metadata.title
        author = metadata.uploader ?? metadata.channel ?? "YouTube"
        duration = metadata.duration
        thumbnail = "https://i.ytimg.com/vi/\(metadata.id)/hqdefault.jpg"
        options = selectedOptions
        defaultKey = defaultQuality.key
    }
}

struct Metadata: Decodable {
    let id: String
    let title: String
    let uploader: String?
    let channel: String?
    let duration: Double?
    let is_live: Bool?
    let live_status: String?
    let formats: [FileFormat]
}

struct DownloadFailure: LocalizedError {
    let errorDescription: String?
    init(_ message: String) { errorDescription = message }
}

struct ToolResult {
    let status: Int32
    let output: Data
    let error: String
}

final class ToolProcess {
    private let process = Process()
    private let outputPipe = Pipe()
    private let errorPipe = Pipe()

    init(executable: URL, args: [String], environment: [String: String], cwd: URL, input: FileHandle = .nullDevice) {
        process.executableURL = executable
        process.arguments = args
        process.environment = environment
        process.currentDirectoryURL = cwd
        process.standardInput = input
        process.standardOutput = outputPipe
        process.standardError = errorPipe
    }

    func start(line: ((String) -> Void)? = nil, errorLine: ((String) -> Void)? = nil,
               finished: @escaping (ToolResult) -> Void) throws {
        try process.run()
        let group = DispatchGroup()
        let output = NSMutableData()
        let errors = NSMutableData()
        func read(_ pipe: Pipe, into destination: NSMutableData, capture: Bool, lines: ((String) -> Void)?) {
            group.enter()
            DispatchQueue.global(qos: .userInitiated).async {
                defer { group.leave() }
                var buffer = Data()
                let handle = pipe.fileHandleForReading
                // A blocking POSIX read returns the bytes currently in the pipe.
                // FileHandle.read(upToCount:) can wait for the whole buffer or EOF.
                var chunk = [UInt8](repeating: 0, count: 32_768)
                while true {
                    let count = Darwin.read(handle.fileDescriptor, &chunk, chunk.count)
                    if count == -1 && errno == EINTR { continue }
                    guard count > 0 else { break }
                    if capture {
                        chunk.withUnsafeBytes { bytes in
                            destination.append(bytes.baseAddress!, length: count)
                        }
                    }
                    if let lines {
                        buffer.append(contentsOf: chunk.prefix(count))
                        while let end = buffer.firstIndex(of: 10) {
                            let text = String(decoding: buffer.prefix(upTo: end), as: UTF8.self)
                            buffer.removeSubrange(...end)
                            DispatchQueue.main.async { lines(text) }
                        }
                    }
                }
                if let lines, !buffer.isEmpty {
                    let text = String(decoding: buffer, as: UTF8.self)
                    DispatchQueue.main.async { lines(text) }
                }
            }
        }
        read(outputPipe, into: output, capture: line == nil, lines: line)
        read(errorPipe, into: errors, capture: true, lines: errorLine)
        DispatchQueue.global(qos: .userInitiated).async {
            self.process.waitUntilExit()
            group.wait()
            let result = ToolResult(status: self.process.terminationStatus, output: output as Data,
                                    error: String(decoding: errors as Data, as: UTF8.self))
            DispatchQueue.main.async { finished(result) }
        }
    }

    func stop() {
        guard process.isRunning else { return }
        let pid = process.processIdentifier
        if getpgid(pid) == pid {
            _ = kill(-pid, SIGTERM)
        } else {
            process.terminate()
        }
        DispatchQueue.main.asyncAfter(deadline: .now() + 1.5) { [self] in
            guard process.isRunning else { return }
            let target = getpgid(pid) == pid ? -pid : pid
            _ = kill(target, SIGKILL)
        }
    }
}

enum Certificates {
    static func prepare(in directory: URL) throws -> URL {
        let systemFile = URL(fileURLWithPath: "/etc/ssl/cert.pem")
        var pem = try String(contentsOf: systemFile, encoding: .utf8)
        var added = Set<Data>()
        for domain in [SecTrustSettingsDomain.user, .admin] {
            var certificates: CFArray?
            guard SecTrustSettingsCopyCertificates(domain, &certificates) == errSecSuccess,
                  let listed = certificates as? [SecCertificate] else { continue }
            for certificate in listed {
                var settings: CFArray?
                guard SecTrustSettingsCopyTrustSettings(certificate, domain, &settings) == errSecSuccess,
                      let rules = settings as? [[String: Any]] else { continue }
                let allowed = rules.isEmpty || rules.contains { rule in
                    guard Set(rule.keys).isSubset(of: [kSecTrustSettingsResult as String]) else { return false }
                    let result = rule[kSecTrustSettingsResult as String] as? UInt32 ?? SecTrustSettingsResult.trustRoot.rawValue
                    return result == SecTrustSettingsResult.trustRoot.rawValue ||
                        result == SecTrustSettingsResult.trustAsRoot.rawValue
                }
                guard allowed else { continue }
                var trust: SecTrust?
                guard SecTrustCreateWithCertificates(certificate, SecPolicyCreateBasicX509(), &trust) == errSecSuccess,
                      let trust, SecTrustEvaluateWithError(trust, nil) else { continue }
                let data = SecCertificateCopyData(certificate) as Data
                guard added.insert(data).inserted else { continue }
                pem += "\n-----BEGIN CERTIFICATE-----\n"
                pem += data.base64EncodedString(options: [.lineLength64Characters, .endLineWithLineFeed])
                pem += "\n-----END CERTIFICATE-----\n"
            }
        }
        let file = directory.appendingPathComponent("trusted-roots.pem")
        try pem.write(to: file, atomically: true, encoding: .utf8)
        return file
    }
}

struct ProgressUpdate: Decodable {
    let status: String?
    let filename: String?
    let downloaded_bytes: Double?
    let total_bytes: Double?
    let total_bytes_estimate: Double?
    let speed: Double?
    let eta: Double?

    private enum CodingKeys: String, CodingKey {
        case status, filename, downloaded_bytes, total_bytes, total_bytes_estimate, speed, eta
    }

    init(from decoder: Decoder) throws {
        let json = try decoder.container(keyedBy: CodingKeys.self)
        status = try? json.decode(String.self, forKey: .status)
        filename = try? json.decode(String.self, forKey: .filename)
        downloaded_bytes = try? json.decode(Double.self, forKey: .downloaded_bytes)
        total_bytes = try? json.decode(Double.self, forKey: .total_bytes)
        total_bytes_estimate = try? json.decode(Double.self, forKey: .total_bytes_estimate)
        speed = try? json.decode(Double.self, forKey: .speed)
        eta = try? json.decode(Double.self, forKey: .eta)
    }
}

struct TransferProgress {
    var bytes: Double
    var total: Double?
    var fraction: Double?
    var speed: Double?
    var eta: Double?
    var track: String?
}

final class TransferJob {
    var record: SavedTransfer
    let quality: Quality
    let resuming: Bool
    var cancelled = false
    var resumeRejected = false
    var finalPath: String?
    var process: ToolProcess?
    private var previous: [String: Double] = [:]

    var folder: URL { record.folder }
    var stage: URL { record.stage }

    init(record: SavedTransfer, quality: Quality, resuming: Bool) {
        self.record = record
        self.quality = quality
        self.resuming = resuming
        if resuming, let files = try? record.mediaFiles() {
            for (index, track) in quality.tracks.enumerated() {
                let stem = quality.tracks.count == 1 ? "source." : "source.f\(track.format_id)."
                let amount = files.filter { $0.url.lastPathComponent.hasPrefix(stem) }.map(\.bytes).max() ?? 0
                previous[String(index)] = Double(amount)
            }
        }
    }

    func update(from update: ProgressUpdate, formatID: String) -> TransferProgress? {
        guard let bytes = update.downloaded_bytes ?? (update.status == "finished" ? update.total_bytes : nil) else { return nil }
        let track = quality.tracks.firstIndex { $0.format_id == formatID }
        let key = track.map(String.init) ?? update.filename ?? formatID
        previous[key] = max(bytes, previous[key] ?? 0)
        let received = previous.values.reduce(0, +)
        let currentTotal = update.total_bytes ?? update.total_bytes_estimate
        let predictedTotal = quality.size.map { Double($0.bytes) }
        let expected = quality.tracks.count == 1 ? currentTotal ?? predictedTotal : predictedTotal

        var progress = TransferProgress(bytes: received)
        if let expected, expected > 0 {
            progress.total = max(received, expected)
            progress.fraction = received / expected
        } else if let track, let currentTotal, currentTotal > 0 {
            progress.fraction = (Double(track) + min(1, bytes / currentTotal)) / Double(quality.tracks.count)
        }
        if let speed = update.speed, speed > 0, update.status != "finished" {
            progress.speed = speed
            if let expected, expected > received {
                progress.eta = (expected - received) / speed
            } else if quality.tracks.count == 1 {
                progress.eta = update.eta
            }
        }
        if quality.tracks.count > 1, let track {
            progress.track = track == 0 ? "Downloading video" : "Downloading audio"
        }
        return progress
    }

    func save(using store: ResumeStore) throws -> URL {
        var source: URL?
        if let checkpoint = record.save {
            if let target = checkpoint.target(in: folder), FileIdentity(target) == checkpoint.identity {
                return target
            }
            if let pending = checkpoint.source(in: stage), FileIdentity(pending) == checkpoint.identity {
                source = pending
            }
        }
        if let finalPath { source = URL(fileURLWithPath: finalPath).standardizedFileURL }
        try record.validateStage()
        guard let source,
              source.deletingLastPathComponent().path == stage.standardizedFileURL.path,
              ["mp4", "webm", "mkv"].contains(source.pathExtension),
              let identity = FileIdentity(source) else {
            throw DownloadFailure("The download finished without a usable video file.")
        }
        let video = record.video
        let normalized = video.title.replacingOccurrences(of: #"[/\\:\p{C}]"#, with: " ", options: .regularExpression)
            .trimmingCharacters(in: CharacterSet.whitespacesAndNewlines.union(CharacterSet(charactersIn: ".")))
        let limited = String(normalized.utf8.prefix(170).reduce(into: Data()) { $0.append($1) }.decodedUTF8)
            .trimmingCharacters(in: .whitespacesAndNewlines)
        let title = limited.isEmpty ? "YouTube video" : limited
        let basename = "\(title) [\(video.id)]"
        var copy = 1
        while true {
            let suffix = copy == 1 ? "" : " (\(copy))"
            let target = folder.appendingPathComponent(basename + suffix).appendingPathExtension(source.pathExtension)
            do {
                record.save = SaveCheckpoint(sourceName: source.lastPathComponent, targetName: target.lastPathComponent, identity: identity)
                try store.write(record)
                try FileManager.default.moveItem(at: source, to: target)
                return target
            } catch let error as CocoaError where error.code == .fileWriteFileExists {
                copy += 1
            }
        }
    }
}

private extension Data {
    var decodedUTF8: String {
        var data = self
        for _ in 0..<4 {
            if let value = String(data: data, encoding: .utf8) { return value }
            if !data.isEmpty { data.removeLast() }
        }
        return ""
    }
}
