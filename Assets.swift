import AppKit
import Foundation

let output = URL(fileURLWithPath: CommandLine.arguments[1], isDirectory: true)
let iconset = output.appendingPathComponent("AppIcon.iconset")
try FileManager.default.createDirectory(at: iconset, withIntermediateDirectories: true)

func bitmap(_ pixels: Int, draw: (CGContext) -> Void) -> Data {
    let context = CGContext(data: nil, width: pixels, height: pixels, bitsPerComponent: 8, bytesPerRow: 0,
                            space: CGColorSpace(name: CGColorSpace.sRGB)!, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!
    draw(context)
    return NSBitmapImageRep(cgImage: context.makeImage()!).representation(using: .png, properties: [:])!
}

func color(_ r: CGFloat, _ g: CGFloat, _ b: CGFloat, _ alpha: CGFloat = 1) -> CGColor {
    CGColor(srgbRed: r, green: g, blue: b, alpha: alpha)
}

func icon(_ pixels: Int) -> Data {
    bitmap(pixels) { ctx in
        ctx.scaleBy(x: CGFloat(pixels) / 1024, y: CGFloat(pixels) / 1024)
        let bounds = CGRect(x: 98, y: 98, width: 828, height: 828)
        let tile = CGPath(roundedRect: bounds, cornerWidth: 185, cornerHeight: 185, transform: nil)
        let space = CGColorSpace(name: CGColorSpace.sRGB)!
        ctx.saveGState()
        ctx.setShadow(offset: CGSize(width: 0, height: -22), blur: 35, color: color(0, 0, 0, 0.4))
        ctx.setFillColor(color(0.06, 0.12, 0.11))
        ctx.addPath(tile)
        ctx.fillPath()
        ctx.restoreGState()
        ctx.addPath(tile)
        ctx.clip()
        let tint = CGGradient(colorsSpace: space, colors: [color(0.21, 0.37, 0.33), color(0.065, 0.12, 0.12)] as CFArray,
                              locations: [0, 1])!
        ctx.drawLinearGradient(tint, start: CGPoint(x: 192, y: 990), end: CGPoint(x: 768, y: 210),
                               options: [.drawsBeforeStartLocation, .drawsAfterEndLocation])
        ctx.setStrokeColor(color(0.67, 0.95, 0.87, 0.23))
        ctx.setLineWidth(6)
        ctx.addPath(tile)
        ctx.strokePath()

        let center = CGPoint(x: 512, y: 512)
        ctx.setStrokeColor(color(0.57, 0.85, 0.77, 0.24))
        ctx.setLineWidth(15)
        ctx.strokeEllipse(in: CGRect(x: 265, y: 265, width: 494, height: 494))
        ctx.setLineCap(.round)
        ctx.setStrokeColor(color(0.45, 0.9, 0.75))
        ctx.setLineWidth(17)
        ctx.addArc(center: center, radius: 247, startAngle: .pi * 0.52, endAngle: -.pi * 0.96, clockwise: true)
        ctx.strokePath()

        ctx.setStrokeColor(color(0.75, 0.98, 0.9))
        ctx.setLineWidth(35)
        ctx.setLineJoin(.round)
        ctx.move(to: CGPoint(x: 512, y: 677))
        ctx.addLine(to: CGPoint(x: 512, y: 460))
        ctx.move(to: CGPoint(x: 430, y: 527))
        ctx.addLine(to: CGPoint(x: 512, y: 444))
        ctx.addLine(to: CGPoint(x: 594, y: 527))
        ctx.move(to: CGPoint(x: 422, y: 390))
        ctx.addLine(to: CGPoint(x: 602, y: 390))
        ctx.strokePath()
    }
}

for size in [16, 32, 128, 256, 512] {
    for scale in [1, 2] {
        let suffix = scale == 2 ? "@2x" : ""
        try icon(size * scale).write(to: iconset.appendingPathComponent("icon_\(size)x\(size)\(suffix).png"))
    }
}
