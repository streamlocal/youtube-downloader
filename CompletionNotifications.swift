import AppKit
import UserNotifications

final class CompletionNotifications: NSObject, UNUserNotificationCenterDelegate {
    private static let category = "download-finished"

    func register() {
        let center = UNUserNotificationCenter.current()
        center.delegate = self
        center.setNotificationCategories([
            UNNotificationCategory(identifier: Self.category, actions: [], intentIdentifiers: [])
        ])
    }

    func post(for file: URL) {
        let center = UNUserNotificationCenter.current()
        let request = Self.request(for: file)
        center.requestAuthorization(options: [.alert]) { granted, error in
            guard granted, error == nil else { return }
            center.add(request) { error in
                if let error { NSLog("Could not post download notification: %@", error.localizedDescription) }
            }
        }
    }

    static func request(for file: URL) -> UNNotificationRequest {
        let content = UNMutableNotificationContent()
        content.title = "Download complete"
        content.body = file.lastPathComponent
        content.categoryIdentifier = category
        content.userInfo = ["filePath": file.path]
        return UNNotificationRequest(identifier: UUID().uuidString, content: content, trigger: nil)
    }

    static func file(in request: UNNotificationRequest) -> URL? {
        guard request.content.categoryIdentifier == category,
              let path = request.content.userInfo["filePath"] as? String,
              (path as NSString).isAbsolutePath else { return nil }
        return URL(fileURLWithPath: path, isDirectory: false)
    }

    func userNotificationCenter(_ center: UNUserNotificationCenter, willPresent notification: UNNotification,
                                withCompletionHandler completionHandler: @escaping (UNNotificationPresentationOptions) -> Void) {
        completionHandler([.banner, .list])
    }

    func userNotificationCenter(_ center: UNUserNotificationCenter, didReceive response: UNNotificationResponse,
                                withCompletionHandler completionHandler: @escaping () -> Void) {
        guard response.actionIdentifier == UNNotificationDefaultActionIdentifier,
              let file = Self.file(in: response.notification.request) else {
            completionHandler()
            return
        }
        DispatchQueue.main.async {
            if FileManager.default.fileExists(atPath: file.path) {
                NSWorkspace.shared.activateFileViewerSelecting([file])
            } else {
                let folder = file.deletingLastPathComponent()
                if FileManager.default.fileExists(atPath: folder.path) {
                    NSWorkspace.shared.open(folder)
                }
            }
            completionHandler()
        }
    }
}
