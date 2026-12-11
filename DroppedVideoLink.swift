import Foundation
import UniformTypeIdentifiers

enum DroppedVideoLink {
    static let types: [UTType] = [.url, .plainText]

    @discardableResult
    static func load(from providers: [NSItemProvider], completion: @escaping (String?) -> Void) -> Bool {
        for type in types {
            guard let provider = providers.first(where: { $0.hasItemConformingToTypeIdentifier(type.identifier) }) else {
                continue
            }
            provider.loadItem(forTypeIdentifier: type.identifier, options: nil) { item, _ in
                let text: String?
                switch item {
                case let url as URL: text = url.absoluteString
                case let string as String: text = string
                case let data as Data: text = String(data: data, encoding: .utf8)
                default: text = nil
                }
                DispatchQueue.main.async { completion(text) }
            }
            return true
        }
        return false
    }
}
