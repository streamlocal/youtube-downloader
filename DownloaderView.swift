import AppKit
import SwiftUI

struct DownloaderView: View {
    @ObservedObject var model: DownloaderApp
    @FocusState private var linkFocused: Bool

    private var selectedQuality: Quality? {
        model.video?.options.first { $0.key == model.quality }
    }

    var body: some View {
        VStack(spacing: 0) {
            ScrollView {
                VStack(alignment: .leading, spacing: 17) {
                    linkField
                    if let error = model.recoveryError {
                        Label(error, systemImage: "exclamationmark.circle")
                            .font(.callout)
                            .foregroundStyle(.red)
                            .fixedSize(horizontal: false, vertical: true)
                    }
                    Divider()
                    if let video = model.video {
                        videoPreview(video)
                        qualityPicker(video)
                            .disabled(model.editingLocked)
                    } else {
                        previewPlaceholder
                    }
                    if let status = model.status {
                        Divider()
                        TransferView(status: status)
                    }
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                .padding(20)
            }
            Divider()
            controls
        }
        .background(Color(nsColor: .windowBackgroundColor))
        .contentShape(Rectangle())
        .onDrop(of: model.editingLocked ? [] : DroppedVideoLink.types,
                isTargeted: $model.dropTargeted, perform: model.loadDrop)
        .overlay {
            if model.dropTargeted && !model.editingLocked {
                RoundedRectangle(cornerRadius: 8)
                    .strokeBorder(Color.accentColor, lineWidth: 2)
                    .padding(4)
                    .allowsHitTesting(false)
                    .accessibilityHidden(true)
            }
        }
        .onAppear { linkFocused = true }
    }

    private var linkField: some View {
        VStack(alignment: .leading, spacing: 7) {
            Text("YouTube link")
                .font(.system(size: 13, weight: .semibold))
                .accessibilityHidden(true)
            HStack(spacing: 8) {
                TextField("YouTube link", text: Binding(get: { model.input }, set: { model.setInput($0) }),
                          prompt: Text("https://www.youtube.com/watch?v=…"))
                    .labelsHidden()
                    .textFieldStyle(.roundedBorder)
                    .focused($linkFocused)
                    .onSubmit(model.submitLink)
                    .disabled(model.editingLocked)

                Button("Paste", action: model.paste)
                    .disabled(model.editingLocked)
            }
            if let error = model.linkError {
                Label(error, systemImage: "exclamationmark.circle")
                    .font(.callout)
                    .foregroundStyle(.red)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
    }

    private var previewPlaceholder: some View {
        HStack(spacing: 13) {
            if model.isLookingUp {
                ProgressView()
                    .controlSize(.small)
                    .frame(width: 22)
                Text("Looking up video…")
            } else {
                Image(systemName: "play.rectangle")
                    .font(.system(size: 20))
                    .frame(width: 22)
                    .accessibilityHidden(true)
                Text("Paste or drop a YouTube link to see available qualities.")
            }
        }
        .foregroundStyle(.secondary)
        .font(.callout)
        .frame(minHeight: 56, alignment: .leading)
    }

    private func videoPreview(_ video: Video) -> some View {
        HStack(spacing: 13) {
            AsyncImage(url: URL(string: video.thumbnail)) { image in
                image.resizable().scaledToFill()
            } placeholder: {
                Image(systemName: "play.rectangle")
                    .font(.system(size: 22))
                    .foregroundStyle(.secondary)
            }
            .frame(width: 112, height: 63)
            .background(Color(nsColor: .controlBackgroundColor))
            .clipShape(RoundedRectangle(cornerRadius: 5))
            .accessibilityHidden(true)

            VStack(alignment: .leading, spacing: 5) {
                Text(video.title)
                    .font(.system(size: 14, weight: .semibold))
                    .lineLimit(2)
                    .help(video.title)
                Text([video.author, video.duration.map(displayDuration)].compactMap { $0 }.joined(separator: "  ·  "))
                    .font(.callout)
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    private func qualityPicker(_ video: Video) -> some View {
        HStack(spacing: 12) {
            Text("Quality").accessibilityHidden(true)
            Picker("Quality", selection: $model.quality) {
                ForEach(video.options, id: \.key) { option in
                    Text(verbatim: qualityTitle(option))
                        .tag(option.key)
                }
            }
            .labelsHidden()
            .pickerStyle(.menu)
            .fixedSize()
            Spacer()
        }
    }

    private func qualityTitle(_ option: Quality) -> String {
        var details = ["\(option.height)p", option.ext.uppercased()]
        if option.fps > 30 { details.append("\(option.fps) fps") }
        if let size = option.size {
            let bytes = ByteCountFormatter.string(fromByteCount: size.bytes, countStyle: .file)
            details.append(size.isApproximate ? "about \(bytes)" : bytes)
        } else {
            details.append("Size unavailable")
        }
        return details.joined(separator: "  ·  ")
    }

    private var controls: some View {
        let folder = model.interrupted?.folder ?? model.destination
        return HStack(spacing: 9) {
            Button(action: model.chooseDestination) {
                Label(folder.lastPathComponent, systemImage: "folder")
                    .lineLimit(1)
            }
            .buttonStyle(.borderless)
            .disabled(model.editingLocked)
            .help("Download folder · " + folder.path)
            .accessibilityLabel("Download folder")
            .accessibilityValue(folder.lastPathComponent)
            Spacer(minLength: 12)
            if model.isTransferring {
                Button("Cancel", action: model.cancel)
                    .keyboardShortcut(.cancelAction)
                    .disabled(model.status?.phase == .cancelling)
            } else if let record = model.interrupted {
                Button("Discard", action: model.discard)
                if record.restartRequired {
                    Button("Start Over", action: model.restart)
                        .keyboardShortcut(.defaultAction)
                } else {
                    Button("Resume", action: model.resume)
                        .keyboardShortcut(.defaultAction)
                }
            } else {
                if model.status?.phase == .complete {
                    Button("Show in Finder", action: model.revealFile)
                }
                Button("Download", action: model.download)
                    .keyboardShortcut(.defaultAction)
                    .disabled(selectedQuality == nil || model.recoveryError != nil)
            }
        }
        .padding(.horizontal, 20)
        .padding(.vertical, 13)
    }
}

private struct TransferView: View {
    let status: TransferDisplay

    var body: some View {
        VStack(alignment: .leading, spacing: 7) {
            HStack(spacing: 7) {
                if status.phase == .complete {
                    Image(systemName: "checkmark.circle")
                        .foregroundStyle(.green)
                        .accessibilityHidden(true)
                }
                Text(title)
                    .fontWeight(.medium)
                Spacer()
                if status.phase == .downloading, let fraction = status.fraction {
                    Text("\(Int(fraction * 100))%")
                        .monospacedDigit()
                        .foregroundStyle(.secondary)
                }
            }
            if [.connecting, .resuming, .downloading, .saving].contains(status.phase) {
                if status.phase == .downloading, let fraction = status.fraction {
                    TransferProgressBar(fraction: fraction)
                } else {
                    ProgressView()
                        .accessibilityLabel(title)
                }
            }

            if status.phase == .downloading {
                HStack(spacing: 12) {
                    if !metrics.isEmpty {
                        Text(metrics.joined(separator: "   ·   "))
                            .foregroundStyle(.secondary)
                            .monospacedDigit()
                            .lineLimit(2)
                    }
                    Spacer(minLength: 0)
                    if status.samples.count > 1 {
                        SpeedTrend(samples: status.samples)
                            .stroke(Color.accentColor.opacity(0.75), style: StrokeStyle(lineWidth: 1.15, lineCap: .round, lineJoin: .round))
                            .frame(width: 78, height: 16)
                            .accessibilityHidden(true)
                            .help("Recent download speed")
                    }
                }
                .font(.callout)
            } else {
                let size = status.bytes.flatMap { bytes -> String? in
                    switch status.phase {
                    case .interrupted, .resuming: return displayBytes(bytes) + " saved"
                    case .complete: return displayBytes(bytes)
                    default: return nil
                    }
                }
                if size != nil || status.detail != nil {
                    Text([size, status.detail].compactMap { $0 }.joined(separator: "  ·  "))
                        .font(.callout)
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                }
            }
        }
        .progressViewStyle(.linear)
    }

    private var title: String {
        switch status.phase {
        case .connecting: return "Connecting to YouTube…"
        case .resuming: return "Resuming download…"
        case .downloading: return status.track ?? "Downloading"
        case .saving: return "Saving video…"
        case .cancelling: return "Cancelling…"
        case .interrupted: return "Download interrupted"
        case .complete: return "Download complete"
        case .cancelled: return "Download cancelled"
        case .failed: return "Download failed"
        }
    }

    private var metrics: [String] {
        var metrics: [String] = []
        if let bytes = status.bytes {
            if let total = status.total {
                metrics.append("\(displayBytes(bytes)) of \(displayBytes(total))")
            } else {
                metrics.append("\(displayBytes(bytes)) downloaded")
            }
        }
        if let speed = status.speed {
            metrics.append("\(displayBytes(speed))/s")
        }
        if let eta = status.eta.flatMap(remainingTime) {
            metrics.append("\(eta) left")
        }
        return metrics
    }
}

private struct TransferProgressBar: View {
    let fraction: Double

    var body: some View {
        GeometryReader { geometry in
            ZStack(alignment: .leading) {
                Capsule().fill(.secondary.opacity(0.2))
                Capsule()
                    .fill(Color.accentColor)
                    .frame(width: geometry.size.width * fraction)
            }
        }
        .frame(height: 6)
        .accessibilityElement(children: .ignore)
        .accessibilityLabel("Download progress")
        .accessibilityValue(Text("\(Int(fraction * 100)) percent"))
    }
}

private struct SpeedTrend: Shape {
    let samples: [Double]

    func path(in rect: CGRect) -> Path {
        guard samples.count > 1, let peak = samples.max(), peak > 0 else { return Path() }
        let interval = rect.width / CGFloat(samples.count - 1)
        return Path { path in
            for (index, sample) in samples.enumerated() {
                let point = CGPoint(x: rect.minX + CGFloat(index) * interval,
                                    y: rect.maxY - 1 - CGFloat(sample / peak) * (rect.height - 2))
                if index == 0 { path.move(to: point) }
                else { path.addLine(to: point) }
            }
        }
    }
}

private func displayBytes(_ bytes: Double) -> String {
    ByteCountFormatter.string(fromByteCount: Int64(bytes.rounded()), countStyle: .file)
}

private func displayDuration(_ duration: Double) -> String {
    let seconds = max(0, Int(duration.rounded()))
    if seconds >= 3600 {
        return String(format: "%d:%02d:%02d", seconds / 3600, seconds / 60 % 60, seconds % 60)
    }
    return String(format: "%d:%02d", seconds / 60, seconds % 60)
}

private func remainingTime(_ seconds: Double) -> String? {
    let formatter = DateComponentsFormatter()
    formatter.unitsStyle = .abbreviated
    formatter.maximumUnitCount = 2
    formatter.allowedUnits = seconds >= 3600 ? [.hour, .minute] : [.minute, .second]
    return formatter.string(from: max(1, seconds))
}
