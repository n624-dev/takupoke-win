import Foundation

// Completely fictional ordinary timetable layouts.
func exportPdfCases() throws -> [[String: Any]] {
    let subjects = [["架空科目A", "架空教員A", ""], ["科A・科B", "教A・教B", "室A・"], ["科A・科B", "教A・教B", "室A"], ["・科B", "教A・教B", "室A・室B"], ["科A", "教A", "（室A）"], ["科CN", "教A", ""], ["科CNES", "教A", ""], ["科IT・科B", "教A・教B", "室A・室B"], ["CN・IT科", "教A", ""]]
    let pdf = subjects.enumerated().map { index, cells -> [String: Any] in
        var glyphs = [PDFGlyph(text: "令和14年度前期時間割", x: 30, y: 20, width: 100, height: 10, sourceLine: 0, sourceOrder: 100)]
        for i in 0..<40 { glyphs.append(PDFGlyph(text: String(i % 8 + 1), x: Double(42 + i * 10), y: 70, width: 5, height: 10, sourceLine: 1, sourceOrder: i)) }
        glyphs.append(contentsOf: [PDFGlyph(text: index < 5 ? "CN" : "1", x: 25, y: 110, width: 8, height: 10, sourceLine: 2, sourceOrder: 40), PDFGlyph(text: "1", x: 5, y: 110, width: 8, height: 10, sourceLine: 3, sourceOrder: 41)])
        for i in 0..<3 { glyphs.append(PDFGlyph(text: cells[i], x: 41, y: Double(96 + i * 12), width: 8, height: 8, sourceLine: 4 + i, sourceOrder: 42 + i)) }
        var rules = [PDFRule(x1: 0, y1: 60, x2: 440, y2: 60), PDFRule(x1: 0, y1: 90, x2: 440, y2: 90), PDFRule(x1: 0, y1: 140, x2: 440, y2: 140), PDFRule(x1: 0, y1: 60, x2: 0, y2: 140), PDFRule(x1: 20, y1: 60, x2: 20, y2: 140)]
        for i in 0...40 { rules.append(PDFRule(x1: Double(40 + i * 10), y1: 60, x2: Double(40 + i * 10), y2: 140)) }
        let page = PDFPageLayout(width: 500, height: 500, glyphs: glyphs, lines: rules)
        let expected: [String: Any]
        do { let parsed = try PDFSchoolParser.parse([page], kind: .timetable, digest: "fictional", name: "fictional.pdf"); expected = ["schoolYear": parsed.schoolYear, "term": parsed.term!, "lessons": try encoded(parsed.lessons)] }
        catch let error as PDFParseError { expected = ["error": error.stage!.label.components(separatedBy: "（")[1].components(separatedBy: "）")[0]] }
        catch { fatalError("Unexpected reference error") }
        return ["id": "pdf-\(index)", "pages": try! encoded([page]), "expected": expected]
    }
    return pdf
}
