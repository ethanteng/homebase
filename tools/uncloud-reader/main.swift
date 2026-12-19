// Reads the words in PDFs, scans and photos for Uncloud, with what every Mac already has: PDFKit for the
// text a PDF holds, and Vision for words that are only a picture (docs/connected-apps.md, What's inside files).
//
// It's asked for one file at a time, a line of JSON each, and answers each with a line:
//
//   {"path": "/…/Roof warranty.pdf"}  ->  {"text": "page one\fpage two"}   or   {"problem": "locked"}
//
// It only reads. Uncloud starts it when there's something to read, and stops it when a file takes too long or
// there's nothing left, so whatever a broken file does to it, it does to nothing else.

import Foundation
import ImageIO
import PDFKit
import Vision

struct Asked: Decodable { let path: String }
struct Answer: Encodable { var text: String? = nil; var problem: String? = nil }

/// As much as Uncloud keeps of one file, and then some: a long book's worth.
let mostCharacters = 1_000_000
let mostPages = 2000
/// Pages that are only pictures take a fifth of a second each or more, and a book of them can wait for somebody to need it.
let mostScanned = 200
/// Wide enough that small print on a full page is still read.
let longestSide: CGFloat = 3000

/// What's wrong when this Mac can't read pictures at all just now, which says nothing about the one it was asked for.
struct NoRecognition: Error {}

func words(in image: CGImage) throws -> String {
    let request = VNRecognizeTextRequest()
    request.recognitionLevel = .accurate
    request.usesLanguageCorrection = true
    if #available(macOS 13.0, *) { request.automaticallyDetectsLanguage = true }
    do { try VNImageRequestHandler(cgImage: image).perform([request]) }
    catch {
        FileHandle.standardError.write(Data("uncloud-reader: \(error)\n".utf8))
        throw NoRecognition()
    }
    return (request.results ?? []).compactMap { $0.topCandidates(1).first?.string }.joined(separator: "\n")
}

/// A page as a picture, for one that holds no words of its own.
func picture(of page: CGPDFPage) -> CGImage? {
    let box = page.getBoxRect(.cropBox)
    let turned = page.rotationAngle % 180 != 0
    let size = turned ? CGSize(width: box.height, height: box.width) : box.size
    guard size.width > 0, size.height > 0, size.width.isFinite, size.height.isFinite else { return nil }
    // 200 dots to the inch, where a page has 72 points to one.
    let scale = min(200 / 72, longestSide / max(size.width, size.height))
    let (width, height) = (Int(size.width * scale), Int(size.height * scale))
    guard width > 8, height > 8,
          let context = CGContext(data: nil, width: width, height: height, bitsPerComponent: 8, bytesPerRow: 0,
                                  space: CGColorSpaceCreateDeviceGray(), bitmapInfo: CGImageAlphaInfo.none.rawValue) else { return nil }
    context.setFillColor(gray: 1, alpha: 1)
    context.fill(CGRect(x: 0, y: 0, width: width, height: height))
    context.scaleBy(x: scale, y: scale)
    context.concatenate(page.getDrawingTransform(.cropBox, rect: CGRect(origin: .zero, size: size), rotate: 0, preserveAspectRatio: true))
    context.interpolationQuality = .high
    context.drawPDFPage(page)
    return context.makeImage()
}

func read(pdf url: URL) throws -> Answer {
    guard let document = PDFDocument(url: url) else { return Answer(problem: "unreadable") }
    if document.isLocked { return Answer(problem: "locked") }
    var pages: [String] = []
    var length = 0
    var scanned = 0
    for index in 0..<min(document.pageCount, mostPages) {
        try autoreleasepool {
            guard let page = document.page(at: index) else { pages.append(""); return }
            var text = page.string ?? ""
            // A stamp or a page number isn't what's on the page, if the rest is a picture.
            if text.filter({ !$0.isWhitespace }).count < 16, scanned < mostScanned, let drawn = page.pageRef, let image = picture(of: drawn) {
                scanned += 1
                let seen = try words(in: image)
                if seen.count > text.count { text = seen }
            }
            pages.append(text.replacingOccurrences(of: "\u{c}", with: "\n"))
            length += text.count
        }
        if length > mostCharacters { break }
    }
    return Answer(text: pages.joined(separator: "\u{c}"))
}

func read(picture url: URL) throws -> Answer {
    guard let source = CGImageSourceCreateWithURL(url as CFURL, nil), CGImageSourceGetCount(source) > 0 else { return Answer(problem: "unreadable") }
    let options: [CFString: Any] = [
        kCGImageSourceCreateThumbnailFromImageAlways: true,
        kCGImageSourceThumbnailMaxPixelSize: longestSide,
        // Turned the way up it was taken.
        kCGImageSourceCreateThumbnailWithTransform: true,
        kCGImageSourceShouldCacheImmediately: true,
    ]
    var pages: [String] = []
    // A scanner can put several pages in one TIFF. A moving picture's frames are all much the same.
    let several = CGImageSourceGetType(source) as String? == "public.tiff"
    for index in 0..<(several ? min(CGImageSourceGetCount(source), mostScanned) : 1) {
        try autoreleasepool {
            guard let image = CGImageSourceCreateThumbnailAtIndex(source, index, options as CFDictionary) else { pages.append(""); return }
            pages.append(try words(in: image))
        }
    }
    return Answer(text: pages.joined(separator: "\u{c}"))
}

// Behind everything else on this Mac, its disk included: nobody is waiting for it.
setpriority(PRIO_DARWIN_PROCESS, 0, PRIO_DARWIN_BG)
setvbuf(stdout, nil, _IOLBF, 0)
let encoder = JSONEncoder()
while let line = readLine() {
    autoreleasepool {
        var answer = Answer(problem: "unreadable")
        if let asked = try? JSONDecoder().decode(Asked.self, from: Data(line.utf8)) {
            let url = URL(fileURLWithPath: asked.path)
            do { answer = url.pathExtension.lowercased() == "pdf" ? try read(pdf: url) : try read(picture: url) }
            catch { answer = Answer(problem: "recognition") }
        }
        let said = (try? encoder.encode(answer)) ?? Data("{\"problem\":\"unreadable\"}".utf8)
        FileHandle.standardOutput.write(said + Data("\n".utf8))
    }
}
