import Foundation
import Darwin

for useRawRead in [false, true] {
    let process = Process()
    let pipe = Pipe()
    process.executableURL = URL(fileURLWithPath: "/bin/sh")
    process.arguments = ["-c", "printf 'first\\n'; sleep 1; printf 'last\\n'"]
    process.standardOutput = pipe
    let start = Date()
    try process.run()
    let handle = pipe.fileHandleForReading
    let output: String
    if useRawRead {
        var buffer = [UInt8](repeating: 0, count: 32_768)
        let count = Darwin.read(handle.fileDescriptor, &buffer, buffer.count)
        output = String(decoding: buffer.prefix(max(0, count)), as: UTF8.self)
    } else {
        let data = try handle.read(upToCount: 32768) ?? Data()
        output = String(decoding: data, as: UTF8.self)
    }
    print(String(format: "%@ first read %.3fs %@", useRawRead ? "read" : "FileHandle", Date().timeIntervalSince(start), output.debugDescription))
    process.waitUntilExit()
}
