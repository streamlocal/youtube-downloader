import AppKit
import SwiftUI
#if VERIFY
import UserNotifications
#endif

struct TransferDisplay {
    enum Phase {
        case connecting, resuming, downloading, saving, cancelling, interrupted, complete, cancelled, failed
    }

    var phase: Phase
    var bytes: Double?
    var total: Double?
    var fraction: Double?
    var speed: Double?
    var eta: Double?
    var track: String?
    var samples: [Double] = []
    var detail: String?
    private var lastSample: TimeInterval = 0

    mutating func receive(_ update: TransferProgress) {
        phase = .downloading
        bytes = update.bytes
        total = update.total
        if let next = update.fraction {
            fraction = max(fraction ?? 0, min(0.99, next))
        }
        speed = update.speed
        eta = update.eta
        track = update.track
        let now = ProcessInfo.processInfo.systemUptime
        if let speed, now - lastSample >= 0.3 {
            samples.append(speed)
            if samples.count > 24 { samples.removeFirst() }
            lastSample = now
        }
    }
}

final class DownloaderApp: NSObject, NSApplicationDelegate, ObservableObject {
    private let fm = FileManager.default
    private let defaults = UserDefaults.standard
    private let notifications = CompletionNotifications()
    private let session: URL
    private var environment: [String: String]?
    private var lookup: ToolProcess?
    private var pendingLookup: DispatchWorkItem?
    private var pendingDrop: UUID?
    private var videoURL: String?
    private var store: ResumeStore?
    private var transfer: TransferJob?
    private var savedFile: URL?
    private var restartQualityKey: String?
    private var quitting = false
    private var window: NSWindow!
    private var toolsURL: URL { Bundle.main.resourceURL!.appendingPathComponent("tools", isDirectory: true) }

    @Published private(set) var destination: URL
    @Published private(set) var input = ""
    @Published private(set) var video: Video?
    @Published private(set) var isLookingUp = false
    @Published private(set) var linkError: String?
    @Published private(set) var status: TransferDisplay?
    @Published private(set) var isTransferring = false
    @Published private(set) var interrupted: SavedTransfer?
    @Published private(set) var recoveryError: String?
    @Published var quality = ""
    @Published var dropTargeted = false

    var editingLocked: Bool { isTransferring || interrupted != nil }

    override init() {
        let downloads = FileManager.default.urls(for: .downloadsDirectory, in: .userDomainMask)[0]
        if let path = UserDefaults.standard.string(forKey: "destination") {
            destination = URL(fileURLWithPath: path, isDirectory: true)
        } else {
            destination = downloads
        }
        session = FileManager.default.temporaryDirectory.appendingPathComponent("yt-downloader-\(UUID().uuidString)",
                                                                                  isDirectory: true)
        super.init()
    }

    func applicationWillFinishLaunching(_ notification: Notification) {
        #if VERIFY
        if ProcessInfo.processInfo.environment["DOWNLOADER_TEST_DIRECTORY"] != nil { return }
        #endif
        notifications.register()
    }

    func applicationDidFinishLaunching(_ notification: Notification) {
        let app = NSApplication.shared
        configureMenu(app)
        loadRecovery()
        let size = CGSize(width: 565, height: 365)
        let style: NSWindow.StyleMask = [.titled, .closable, .miniaturizable, .resizable]
        window = NSWindow(contentRect: CGRect(origin: .zero, size: size), styleMask: style, backing: .buffered, defer: false)
        window.title = "YouTube Downloader"
        window.isMovable = true
        window.isReleasedWhenClosed = false
        window.contentMinSize = CGSize(width: 465, height: 330)
        window.contentView = NSHostingView(rootView: DownloaderView(model: self))
        window.center()
        #if VERIFY
        let testing = ProcessInfo.processInfo.environment["DOWNLOADER_TEST_DIRECTORY"] != nil
        #else
        let testing = false
        #endif
        if !testing {
            let frameName = "Downloader Window"
            window.setFrameUsingName(frameName)
            window.setFrameAutosaveName(frameName)
        }
        window.makeKeyAndOrderFront(nil)
        app.activate(ignoringOtherApps: true)

        #if VERIFY
        beginVerification()
        #endif
    }

    private func configureMenu(_ app: NSApplication) {
        let mainMenu = NSMenu()
        let appMenu = NSMenuItem()
        mainMenu.addItem(appMenu)
        appMenu.submenu = NSMenu()
        appMenu.submenu?.addItem(withTitle: "Quit YouTube Downloader", action: #selector(NSApplication.terminate(_:)), keyEquivalent: "q")
        let edit = NSMenuItem()
        mainMenu.addItem(edit)
        edit.submenu = NSMenu(title: "Edit")
        for (title, key, action) in [
            ("Undo", "z", "undo:"), ("Cut", "x", "cut:"), ("Copy", "c", "copy:"),
            ("Paste", "v", "paste:"), ("Select All", "a", "selectAll:")
        ] {
            edit.submenu?.addItem(withTitle: title, action: Selector(action), keyEquivalent: key)
        }
        let windowMenu = NSMenuItem()
        mainMenu.addItem(windowMenu)
        windowMenu.submenu = NSMenu(title: "Window")
        windowMenu.submenu?.addItem(withTitle: "Close", action: #selector(NSWindow.performClose(_:)), keyEquivalent: "w")
        windowMenu.submenu?.addItem(withTitle: "Minimize", action: #selector(NSWindow.performMiniaturize(_:)), keyEquivalent: "m")
        app.windowsMenu = windowMenu.submenu
        app.mainMenu = mainMenu
    }

    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool { true }

    func applicationShouldTerminate(_ sender: NSApplication) -> NSApplication.TerminateReply {
        guard let transfer else { return .terminateNow }
        quitting = true
        transfer.process?.stop()
        return .terminateCancel
    }

    func applicationWillTerminate(_ notification: Notification) {
        pendingLookup?.cancel()
        lookup?.stop()
        try? fm.removeItem(at: session)
    }

    func chooseDestination() {
        guard !editingLocked else { return }
        let picker = NSOpenPanel()
        picker.canChooseDirectories = true
        picker.canChooseFiles = false
        picker.canCreateDirectories = true
        picker.allowsMultipleSelection = false
        picker.directoryURL = destination
        picker.prompt = "Choose folder"
        picker.beginSheetModal(for: window) { result in
            guard result == .OK, let directory = picker.url else { return }
            self.destination = directory
            self.defaults.set(directory.path, forKey: "destination")
        }
    }

    func paste() {
        guard !editingLocked else { return }
        guard let text = NSPasteboard.general.string(forType: .string), !text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
            linkError = "The clipboard is empty."
            return
        }
        setInput(text, immediately: true)
    }

    func loadDrop(_ providers: [NSItemProvider]) -> Bool {
        guard !editingLocked else { return false }
        let id = UUID()
        let accepted = DroppedVideoLink.load(from: providers) { [weak self] dropped in
            guard let self, self.pendingDrop == id, !self.editingLocked else { return }
            self.pendingDrop = nil
            guard let dropped, let url = Self.normalize(dropped.trimmingCharacters(in: .whitespacesAndNewlines)) else {
                self.linkError = "Drop a link to a single YouTube video or Short."
                return
            }
            self.setInput(url, immediately: true)
        }
        if accepted {
            pendingDrop = id
            linkError = nil
        }
        return accepted
    }

    func setInput(_ text: String, immediately: Bool = false) {
        guard !editingLocked, text != input || immediately else { return }
        pendingDrop = nil
        restartQualityKey = nil
        input = text
        linkError = nil
        clearLookup()
        status = nil
        savedFile = nil
        let value = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !value.isEmpty else { return }
        if immediately {
            inspect(value)
        } else {
            let task = DispatchWorkItem { [weak self] in self?.inspect(value) }
            pendingLookup = task
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.35, execute: task)
        }
    }

    func submitLink() {
        guard video == nil, !isLookingUp else { return }
        setInput(input, immediately: true)
    }

    func revealFile() {
        if let savedFile, fm.fileExists(atPath: savedFile.path) {
            NSWorkspace.shared.activateFileViewerSelecting([savedFile])
        } else {
            NSWorkspace.shared.open(destination)
        }
    }

    func cancel() {
        guard let transfer, !transfer.cancelled else { return }
        transfer.cancelled = true
        status?.phase = .cancelling
        transfer.process?.stop()
    }

    private func loadRecovery() {
        do {
            let support = try fm.url(for: .applicationSupportDirectory, in: .userDomainMask,
                                     appropriateFor: nil, create: false)
            var directory = support.appendingPathComponent("YouTube Downloader", isDirectory: true)
            #if VERIFY
            if let folder = ProcessInfo.processInfo.environment["DOWNLOADER_TEST_DIRECTORY"] {
                directory = URL(fileURLWithPath: folder, isDirectory: true).appendingPathComponent("recovery", isDirectory: true)
            }
            #endif
            let store = try ResumeStore(directory: directory)
            self.store = store
            guard let record = try store.load(), let quality = record.quality else { return }
            destination = record.folder
            input = record.url
            videoURL = record.url
            video = record.video
            self.quality = quality.key
            if let checkpoint = record.save,
               let target = checkpoint.target(in: record.folder), FileIdentity(target) == checkpoint.identity {
                do {
                    try store.clear(record)
                    showCompleted(target, in: record.folder)
                } catch {
                    showInterrupted(record, reason: "The video was saved. Resume to finish cleaning up the partial files.")
                }
            } else {
                showInterrupted(record)
            }
        } catch {
            recoveryError = error.localizedDescription
        }
    }

    func resume() {
        guard transfer == nil, let record = interrupted, !record.restartRequired else { return }
        start(record, resuming: true)
    }

    func discard() {
        guard transfer == nil, let record = interrupted, let store else { return }
        do {
            try store.clear(record)
            interrupted = nil
            status = TransferDisplay(phase: .cancelled)
        } catch {
            showInterrupted(record, reason: "Couldn’t remove the saved download. " + error.localizedDescription)
        }
    }

    func restart() {
        guard let record = interrupted, record.restartRequired else { return }
        discard()
        guard interrupted == nil else { return }
        setInput(record.url, immediately: true)
        if isLookingUp { restartQualityKey = record.qualityKey }
    }

    private func makeTool(_ args: [String], input: FileHandle = .nullDevice) throws -> ToolProcess {
        if environment == nil {
            try fm.createDirectory(at: session, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
            let roots = try Certificates.prepare(in: session)
            var childEnvironment = ProcessInfo.processInfo.environment
            childEnvironment["SSL_CERT_FILE"] = roots.path
            childEnvironment["REQUESTS_CA_BUNDLE"] = roots.path
            childEnvironment["CURL_CA_BUNDLE"] = roots.path
            childEnvironment["DENO_CERT"] = roots.path
            childEnvironment["PYTHONUTF8"] = "1"
            environment = childEnvironment
        }
        let base = [
            "--ignore-config", "--compat-options", "no-certifi", "--no-playlist",
            "--no-colors", "--socket-timeout", "15", "--retries", "2", "--extractor-retries", "1",
            "--no-js-runtimes", "--js-runtimes", "deno:" + toolsURL.appendingPathComponent("deno").path,
            "--ffmpeg-location", toolsURL.path
        ]
        var arguments = args
        #if VERIFY
        if let fixture = ProcessInfo.processInfo.environment["DOWNLOADER_TEST_INFO_JSON"], arguments.count >= 2 {
            arguments.removeLast(2)
            arguments += ["--load-info-json", fixture]
        }
        #endif
        return ToolProcess(executable: toolsURL.appendingPathComponent("yt-dlp"), args: base + arguments,
                           environment: environment ?? [:], cwd: session, input: input)
    }

    static func normalize(_ input: String) -> String? {
        guard input.utf8.count <= 4096,
              let link = URLComponents(string: input), let host = link.host?.lowercased(),
              ["https", "http"].contains(link.scheme?.lowercased() ?? ""), link.user == nil, link.password == nil,
              link.port == nil else { return nil }
        let parts = link.path.split(separator: "/").map(String.init)
        let id: String?
        if host == "youtu.be" {
            id = parts.count == 1 ? parts.first : nil
        } else if ["youtube.com", "www.youtube.com", "m.youtube.com", "music.youtube.com"].contains(host) {
            if parts == ["watch"] {
                id = link.queryItems?.first(where: { $0.name == "v" })?.value
            } else {
                id = parts.count == 2 && ["shorts", "live", "embed", "v"].contains(parts[0]) ? parts[1] : nil
            }
        } else {
            id = nil
        }
        guard let id, id.range(of: #"^[A-Za-z0-9_-]{11}$"#, options: .regularExpression) != nil else { return nil }
        return "https://www.youtube.com/watch?v=" + id
    }

    private func clearLookup() {
        pendingLookup?.cancel()
        pendingLookup = nil
        lookup?.stop()
        lookup = nil
        video = nil
        videoURL = nil
        quality = ""
        isLookingUp = false
    }

    private func inspect(_ input: String) {
        pendingLookup = nil
        guard !editingLocked else { return }
        guard let url = Self.normalize(input) else {
            linkError = "Paste a link to a single YouTube video or Short."
            return
        }
        isLookingUp = true
        do {
            let job = try makeTool(["--skip-download", "--dump-single-json", "--", url])
            lookup = job
            try job.start { [weak self, weak job] result in
                guard let self, let job, self.lookup === job else { return }
                self.lookup = nil
                do {
                    guard result.status == 0 else { throw DownloadFailure(self.message(for: result.error)) }
                    let metadata = try JSONDecoder().decode(Metadata.self, from: result.output)
                    guard url == "https://www.youtube.com/watch?v=" + metadata.id else {
                        throw DownloadFailure("YouTube returned a different video for this link.")
                    }
                    let video = try Video(metadata: metadata)
                    self.videoURL = url
                    self.quality = video.defaultKey
                    self.video = video
                } catch {
                    self.linkError = (error as? DownloadFailure)?.localizedDescription ?? "The video information couldn’t be read. Press Return to retry."
                }
                self.isLookingUp = false
                if let preferred = self.restartQualityKey {
                    self.restartQualityKey = nil
                    if let video = self.video {
                        if video.options.contains(where: { $0.key == preferred }) {
                            self.quality = preferred
                            self.download()
                        } else {
                            self.linkError = "The original quality is unavailable. Choose another quality to start over."
                        }
                    }
                }
            }
        } catch {
            lookup = nil
            isLookingUp = false
            restartQualityKey = nil
            linkError = "The download engine couldn’t start. " + error.localizedDescription
        }
    }

    func download() {
        guard !editingLocked, let video, videoURL != nil,
              let selected = video.options.first(where: { $0.key == quality }) else { return }
        start(SavedTransfer(id: UUID(), folder: destination, video: video, qualityKey: selected.key), resuming: false)
    }

    private func start(_ record: SavedTransfer, resuming: Bool) {
        guard let store, let quality = record.quality else { return }
        let job = TransferJob(record: record, quality: quality, resuming: resuming)
        transfer = job
        interrupted = nil
        isTransferring = true
        let saved = resuming ? record.savedBytes() : 0
        status = TransferDisplay(phase: resuming ? .resuming : .connecting, bytes: saved > 0 ? saved : nil)
        savedFile = nil
        do {
            if resuming, let checkpoint = record.save,
               [checkpoint.source(in: job.stage), checkpoint.target(in: job.folder)]
                .compactMap({ $0 }).contains(where: { FileIdentity($0) == checkpoint.identity }) {
                finish(job, result: ToolResult(status: 0, output: Data(), error: ""))
                return
            }
            try store.write(record)
            if !fm.fileExists(atPath: job.stage.path) {
                try fm.createDirectory(at: job.stage, withIntermediateDirectories: false, attributes: [.posixPermissions: 0o700])
            }
            try record.validateStage()
            let format = quality.tracks.map(\.format_id).joined(separator: "+")
            let escaped = job.stage.path.replacingOccurrences(of: "%", with: "%%") + "/source.%(ext)s"
            let args = [
                "--no-simulate", "--no-quiet", "--newline", "--progress", "--progress-delta", "0.2",
                "--continue", "--part", "--abort-on-unavailable-fragments",
                "--progress-template", "download:DL%(info.format_id)s|%(progress)j",
                "--progress-template", "postprocess:PP%(progress.status)s",
                "--print", "after_move:FILE%(filepath)j",
                "--format", format, "--merge-output-format", quality.ext,
                "--paths", job.stage.path, "--output", escaped, "--", record.url
            ]
            let engine = try makeTool(args, input: store.lock)
            job.process = engine
            try engine.start(line: { [weak self, weak job] line in
                guard let self, let job, self.transfer === job, !job.cancelled, !job.resumeRejected else { return }
                self.transferLine(line, for: job)
            }, errorLine: { [weak self, weak job] line in
                guard let self, let job, self.transfer === job, !job.cancelled, !job.resumeRejected else { return }
                guard line.contains("[download] Unable to resume") else { return }
                self.transferLine(line, for: job)
            }, finished: { [weak self, weak job] result in
                guard let self, let job, self.transfer === job else { return }
                self.finish(job, result: result)
            })
        } catch {
            let message = fm.isWritableFile(atPath: job.folder.path)
                ? error.localizedDescription
                : "The selected folder is unavailable. Choose a different folder and try again."
            finish(job, result: ToolResult(status: 1, output: Data(), error: "ERROR: " + message))
        }
    }

    private func transferLine(_ line: String, for job: TransferJob) {
        if job.resuming, line.trimmingCharacters(in: .whitespacesAndNewlines) == "[download] Unable to resume" {
            job.resumeRejected = true
            job.process?.stop()
            return
        }
        if line.hasPrefix("DL"), let delimiter = line.firstIndex(of: "|") {
            let format = String(line.dropFirst(2)[..<delimiter])
            let data = Data(line[line.index(after: delimiter)...].utf8)
            if let update = try? JSONDecoder().decode(ProgressUpdate.self, from: data),
               let progress = job.update(from: update, formatID: format) {
                guard status?.phase != .saving else { return }
                status?.receive(progress)
                #if VERIFY
                if progress.bytes > 0, (progress.fraction ?? 0) < 0.95, progress.speed != nil {
                    verificationProgress = true
                }
                #endif
            }
        } else if line == "PPstarted", status?.phase == .downloading {
            status?.phase = .saving
        } else if line.hasPrefix("FILE") {
            job.finalPath = try? JSONDecoder().decode(String.self, from: Data(line.dropFirst(4).utf8))
        }
    }

    private func finish(_ job: TransferJob, result: ToolResult) {
        guard let store else { return }
        defer {
            transfer = nil
            isTransferring = false
            if quitting {
                DispatchQueue.main.async { NSApplication.shared.terminate(nil) }
            }
        }
        if job.cancelled {
            do {
                try store.clear(job.record)
                status = TransferDisplay(phase: .cancelled)
            } catch {
                showInterrupted(job.record, reason: "Couldn’t remove the saved download. " + error.localizedDescription)
            }
            return
        }
        if job.resumeRejected || result.status != 0 {
            let unavailable = result.error.localizedCaseInsensitiveContains("requested format is not available")
            job.record.restartRequired = job.resumeRejected || unavailable
            let reason: String
            if job.resumeRejected { reason = "This stream can’t continue from the saved data." }
            else if quitting { reason = "Your progress was saved when the app closed." }
            else { reason = message(for: result.error) }
            if quitting || job.resuming || job.record.savedBytes() > 0 {
                keepInterrupted(job, reason: reason)
            } else {
                do {
                    try store.clear(job.record)
                    status = TransferDisplay(phase: .failed, detail: reason)
                } catch {
                    showInterrupted(job.record, reason: reason)
                }
            }
            return
        }
        do {
            let output = try job.save(using: store)
            try store.clear(job.record)
            showCompleted(output, in: job.folder)
        } catch {
            keepInterrupted(job, reason: error.localizedDescription)
        }
    }

    private func keepInterrupted(_ job: TransferJob, reason: String) {
        job.record.interruption = reason
        do {
            try store?.write(job.record)
            showInterrupted(job.record)
        } catch {
            showInterrupted(job.record, reason: reason + " The recovery record couldn’t be updated.")
        }
    }

    private func showInterrupted(_ record: SavedTransfer, reason: String? = nil) {
        interrupted = record
        let bytes = record.savedBytes()
        status = TransferDisplay(phase: .interrupted, bytes: bytes > 0 ? bytes : nil,
                                 detail: reason ?? record.interruption)
    }

    private func showCompleted(_ output: URL, in folder: URL) {
        savedFile = output
        let info = try? output.resourceValues(forKeys: [.fileSizeKey])
        status = TransferDisplay(phase: .complete, bytes: info?.fileSize.map(Double.init),
                                 fraction: 1, detail: "Saved to " + folder.lastPathComponent)
        #if VERIFY
        if ProcessInfo.processInfo.environment["DOWNLOADER_TEST_DIRECTORY"] != nil {
            verificationNotification = CompletionNotifications.request(for: output)
            return
        }
        #endif
        notifications.post(for: output)
    }

    private func message(for error: String) -> String {
        let lines = error.split(separator: "\n")
        let explanation = lines.last(where: { $0.hasPrefix("ERROR:") })
            .map { String($0.dropFirst(6)).trimmingCharacters(in: .whitespaces) } ?? "The download engine returned an error. Try again."
        if explanation.localizedCaseInsensitiveContains("certificate verify failed") {
            return "The network’s certificate couldn’t be verified. Check your Mac’s network settings and try again."
        }
        if explanation.localizedCaseInsensitiveContains("requested format is not available") {
            return "That quality is unavailable. Pick another quality, or paste the link again to refresh the list."
        }
        if explanation.localizedCaseInsensitiveContains("HTTP Error 403") {
            return "The video server refused the download (HTTP 403). Check that you can access the video."
        }
        if ["timed out", "connection reset", "network is unreachable", "incomplete read", "HTTP Error 503"]
            .contains(where: { explanation.localizedCaseInsensitiveContains($0) }) {
            return "The connection ended before the download could finish."
        }
        return String(explanation.prefix(240))
    }

    #if VERIFY
    private var verificationProgress = false
    private var verificationNotification: UNNotificationRequest?

    private func beginVerification() {
        let environment = ProcessInfo.processInfo.environment
        guard let folder = environment["DOWNLOADER_TEST_DIRECTORY"], let url = environment["DOWNLOADER_TEST_URL"] else { return }
        let output = URL(fileURLWithPath: folder, isDirectory: true)
        destination = output
        let scenario = environment["DOWNLOADER_TEST_SCENARIO"] ?? "complete"
        let limit = ProcessInfo.processInfo.systemUptime + 120
        func check(_ stage: String, advance: @escaping () -> Bool) {
            if advance() { return }
            guard ProcessInfo.processInfo.systemUptime < limit, self.linkError == nil, self.status?.phase != .failed else {
                print("FAILED \(stage): \(self.linkError ?? self.status?.detail ?? "timed out")")
                exit(1)
            }
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.1) { check(stage, advance: advance) }
        }
        func snapshot(_ name: String) {
            guard let view = window.contentView?.superview, let bitmap = view.bitmapImageRepForCachingDisplay(in: view.bounds) else { return }
            view.layoutSubtreeIfNeeded()
            view.cacheDisplay(in: view.bounds, to: bitmap)
            if let png = bitmap.representation(using: .png, properties: [:]) {
                try? png.write(to: output.appendingPathComponent(name + ".png"))
            }
        }
        if ["restore", "reject-resume", "start-over", "discard"].contains(scenario) {
            guard let record = interrupted, record.restartRequired || (status?.bytes ?? 0) > 0 else {
                print("FAILED: no interrupted download was recovered")
                exit(1)
            }
            print("RECOVERED \(Int(status?.bytes ?? 0)) bytes for \(record.qualityKey)p")
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.5) {
                snapshot("interrupted")
                if scenario == "discard" {
                    self.discard()
                    guard self.interrupted == nil, self.status?.phase == .cancelled, !self.fm.fileExists(atPath: record.stage.path) else {
                        print("FAILED: discard left a pending download")
                        exit(1)
                    }
                    print("VERIFIED discard")
                    NSApplication.shared.terminate(nil)
                    return
                }
                if scenario == "start-over" {
                    guard record.restartRequired else { print("FAILED: restart was not offered"); exit(1) }
                    self.restart()
                } else {
                    self.resume()
                }
                check("recovering interrupted transfer") {
                    if scenario == "reject-resume" {
                        guard !self.isTransferring, self.interrupted?.restartRequired == true else { return false }
                    } else {
                        guard !self.isTransferring, self.status?.phase == .complete, self.savedFile != nil,
                              !self.fm.fileExists(atPath: record.stage.path) else { return false }
                    }
                    print("VERIFIED \(scenario)")
                    NSApplication.shared.terminate(nil)
                    return true
                }
            }
            return
        }
        guard window.isMovable, window.styleMask.contains(.titled),
              !window.styleMask.contains(.fullSizeContentView),
              window.contentLayoutRect.height < window.frame.height else {
            print("FAILED: window has no native draggable title bar")
            exit(1)
        }
        setInput("https://example.com/video", immediately: true)
        guard linkError != nil else { print("FAILED: accepted an invalid URL"); exit(1) }
        if scenario == "drop-url" || scenario == "drop-text" {
            let provider = scenario == "drop-url"
                ? NSItemProvider(object: NSURL(string: url)!)
                : NSItemProvider(object: ("  " + url + "  ") as NSString)
            guard loadDrop([provider]) else { print("FAILED: link provider was rejected"); exit(1) }
        } else {
            setInput(url, immediately: true)
        }
        check("loading link") {
            guard let video = self.video, let lowest = video.options.last, video.options.count > 1 else { return false }
            if scenario == "drop-url" || scenario == "drop-text" {
                guard self.input == Self.normalize(url), !self.isTransferring else {
                    print("FAILED: dropped link did not open in the quality picker")
                    exit(1)
                }
                print("VERIFIED \(scenario) loaded \(video.options.count) qualities")
                if scenario == "drop-text" {
                    NSApplication.shared.terminate(nil)
                    return true
                }
            }
            let estimates = video.options.compactMap { option in
                option.size.map { "\(option.height)p=\($0.bytes)" }
            }
            print("BEFORE DOWNLOAD \(estimates.joined(separator: ", "))")
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.8) {
                snapshot("ready")
                self.quality = scenario == "cancel" ? video.defaultKey : lowest.key
                self.download()
                if scenario == "network-drop" {
                    check("retaining the partial download after a connection failure") {
                        guard self.interrupted != nil, !self.isTransferring, (self.status?.bytes ?? 0) > 0 else { return false }
                        print("VERIFIED network drop with \(Int(self.status?.bytes ?? 0)) bytes saved")
                        NSApplication.shared.terminate(nil)
                        return true
                    }
                    return
                }
                if scenario == "quit" {
                    check("receiving bytes before quitting") {
                        guard self.isTransferring, let bytes = self.status?.bytes, bytes >= 131_072 else { return false }
                        print("QUITTING with \(Int(bytes)) bytes downloaded")
                        NSApplication.shared.terminate(nil)
                        return true
                    }
                    return
                }
                check("receiving live progress") {
                    guard self.verificationProgress, self.isTransferring, self.status?.phase == .downloading else { return false }
                    print("LIVE bytes=\(self.status?.bytes ?? 0) fraction=\(self.status?.fraction ?? 0) speed=\(self.status?.speed ?? 0)")
                    DispatchQueue.main.asyncAfter(deadline: .now() + 0.35) {
                        snapshot("downloading")
                        if scenario == "cancel" { self.cancel() }
                        check("finishing transfer") {
                            let expected: TransferDisplay.Phase = scenario == "cancel" ? .cancelled : .complete
                            guard self.status?.phase == expected, !self.isTransferring else { return false }
                            let files = (try? self.fm.contentsOfDirectory(atPath: output.path)) ?? []
                            guard !files.contains(where: { $0.hasPrefix(".youtube-download-") }),
                                  scenario == "cancel" || self.savedFile.map({ self.fm.fileExists(atPath: $0.path) }) == true else {
                                print("FAILED: missing movie or leftover partial file")
                                exit(1)
                            }
                            if scenario == "cancel" {
                                guard self.verificationNotification == nil else {
                                    print("FAILED: cancel created a completion notification")
                                    exit(1)
                                }
                            } else {
                                guard let savedFile = self.savedFile, let notification = self.verificationNotification,
                                      CompletionNotifications.file(in: notification)?.standardizedFileURL == savedFile.standardizedFileURL,
                                      notification.content.body == savedFile.lastPathComponent else {
                                    print("FAILED: completion notification did not target the saved file")
                                    exit(1)
                                }
                                print("VERIFIED notification targets \(savedFile.lastPathComponent)")
                            }
                            print("VERIFIED \(scenario) \(self.quality)p, saved bytes=\(self.status?.bytes ?? 0)")
                            NSApplication.shared.terminate(nil)
                            return true
                        }
                    }
                    return true
                }
            }
            return true
        }
    }
    #endif
}

let app = NSApplication.shared
let controller = DownloaderApp()
app.setActivationPolicy(.regular)
app.delegate = controller
app.run()
