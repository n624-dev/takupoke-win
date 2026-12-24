#if canImport(CryptoKit)
import CryptoKit
#else
import Crypto
#endif
import Foundation

// Completely fictional pages that the ordinary parser refuses, read by the original rule-based recovery.
private struct Cell { var row: Int; var column: Int; var lines: [String]; var x = 2.0; var y = 8.0; var pitch = 11.0; var step = 3.0 }
private struct Extra { var text: String; var x: Double; var y: Double; var step = 3.0 }

/// The usual one-page layout: five weekdays of eight periods, grades in merged cells, one row for each class.
private func weekPage(title: String = "令和8年度 前期時間割", classes: [(String, [String])] = [("1", ["1", "2", "3"])], days: [String] = ["月", "火", "水", "木", "金"],
                      cells: [Cell] = [], merged: [(row: Int, edge: Int)] = [], cuts: [(row: Int, column: Int, y: Double)] = [], extra: [Extra] = [], periods: Int = 40) -> Drawing {
    let count = classes.reduce(0) { $0 + $1.1.count }, bottom = 80 + Double(count) * 45
    var d = Drawing(ordered: true, height: 4, size: (1750, 1000))
    d.write(title, 20, 15, 4)
    for (i, day) in days.enumerated() { d.write(day, 255 + Double(i) * 320, 48) }
    for i in 0..<periods { d.write(String(i % 8 + 1), 118 + Double(i) * 40, 68) }
    d.line(0, 60, 1700, 60); d.line(0, 80, 1700, 80); d.line(0, 60, 0, bottom); d.line(60, 60, 60, bottom)
    for i in 0...40 {
        let x = 100 + Double(i) * 40, open = Set(merged.filter { $0.edge == i }.map(\.row))
        var top = 60.0
        for row in 0..<count where open.contains(row) {
            if 80 + Double(row) * 45 > top { d.line(x, top, x, 80 + Double(row) * 45) }
            top = 125 + Double(row) * 45
        }
        if top < bottom { d.line(x, top, x, bottom) }
    }
    var row = 0
    for (grade, names) in classes {
        if !grade.isEmpty { d.write(grade, 28, 80 + (Double(row) + Double(names.count) / 2) * 45 - 2) }
        for (i, name) in names.enumerated() {
            d.write(name, 76, 100 + Double(row) * 45); row += 1
            d.line(i == names.count - 1 ? 0 : 60, 80 + Double(row) * 45, 1700, 80 + Double(row) * 45)
        }
    }
    for cut in cuts { d.line(100 + Double(cut.column) * 40, 80 + Double(cut.row) * 45 + cut.y, 140 + Double(cut.column) * 40, 80 + Double(cut.row) * 45 + cut.y) }
    for cell in cells {
        for (i, text) in cell.lines.enumerated() where !text.isEmpty { d.write(text, 100 + Double(cell.column) * 40 + cell.x, 80 + Double(cell.row) * 45 + cell.y + Double(i) * cell.pitch, cell.step) }
    }
    for e in extra { d.write(e.text, e.x, e.y, e.step) }
    return d
}
private let allClasses = ["1-1", "1-2", "1-3"] + (2...5).flatMap { year in ["CN", "ES", "IT"].map { "\(year)-\($0)" } } + ["AI-1", "AI-2"]
/// A closed table with a single weekday; the page has no merged cells and no grade column.
private func dayPage(_ day: String, title: String = "令和8年度 前期時間割", classes: [String] = allClasses, cells: [Cell] = [], extra: [Extra] = [], openEdge: Bool = false) -> Drawing {
    let bottom = 100 + Double(classes.count) * 45
    var d = Drawing(ordered: true, height: 4, size: (450, 950))
    d.write(title, 20, 15, 4); d.write(day, 215, 48)
    d.line(100, 40, 420, 40); d.line(20, 60, 420, 60); d.line(20, 80, 420, 80); d.line(20, 60, 20, bottom - 20)
    for i in 0..<8 { d.write(String(i + 1), 118 + Double(i) * 40, 68) }
    for i in 0...8 { d.line(100 + Double(i) * 40, i == 0 || i == 8 ? 40 : 60, 100 + Double(i) * 40, openEdge && i == 4 ? 300 : bottom - 20) }
    for (i, name) in classes.enumerated() { d.write(name, 40, 98 + Double(i) * 45); d.line(20, 125 + Double(i) * 45, 420, 125 + Double(i) * 45) }
    for cell in cells {
        for (i, text) in cell.lines.enumerated() where !text.isEmpty { d.write(text, 100 + Double(cell.column) * 40 + cell.x, 80 + Double(cell.row) * 45 + cell.y + Double(i) * cell.pitch, cell.step) }
    }
    for e in extra { d.write(e.text, e.x, e.y, e.step) }
    return d
}
private func week(_ change: (Int) -> [Cell]) -> [Drawing] { ["月曜日", "火", "水曜", "木", "金"].enumerated().map { dayPage($0.element, cells: change($0.offset)) } }

private func recoveryPages() -> [(String, RecoveryDocumentKind, [Drawing])] {
    let plain = Cell(row: 0, column: 8, lines: ["架空科目甲", "架空教員乙", "架空室丙"])
    func one(_ id: String, _ cells: [Cell], merged: [(row: Int, edge: Int)] = [], cuts: [(row: Int, column: Int, y: Double)] = [], extra: [Extra] = []) -> (String, RecoveryDocumentKind, [Drawing]) {
        ("week-" + id, .timetable, [weekPage(cells: cells + [plain], merged: merged, cuts: cuts, extra: extra)])
    }
    /// Labels printed over two rows with their values beside them.
    func folded(subject: String = "架空甲", teacher: String = "架空乙", shift: Double = 0, whole: Bool = false) -> [Extra] {
        [(whole ? "授業" : "科", 102.0, 82.0), (whole ? "科目:" : "目:", 102, 88), (subject, 122, 82 + shift), ("担当", 102, 96), ("教員:", 102, 102), (teacher, 122, 102 + shift), ("教室:", 102, 111), ("架空丙", 122, 111)].filter { !$0.0.isEmpty }.map { Extra(text: $0.0, x: $0.1, y: $0.2) }
    }
    let labelled = ["科目:架空甲", "教員:架空乙", "教室:架空丙"]
    var cases = [
        one("plain", []),
        one("labels", [Cell(row: 0, column: 0, lines: labelled), Cell(row: 1, column: 3, lines: ["担当者:架空乙", "授業名:架空甲", "場所:"]), Cell(row: 2, column: 39, lines: ["会場：架空丙", "科目：架空甲", "担当："])]),
        one("labels-no-subject", [Cell(row: 0, column: 0, lines: ["科目:", "教員:架空乙", "教室:架空丙"])]),
        one("labels-two", [Cell(row: 0, column: 0, lines: ["科目:甲", "教員:乙"])]),
        one("labels-repeated", [Cell(row: 0, column: 0, lines: ["科目:甲", "教員:乙", "教員:丙"])]),
        one("labels-parallel", [Cell(row: 0, column: 0, lines: ["科目:甲・乙", "教員:丙・丁", "教室:戊"])]),
        one("labels-parallel-subject", [Cell(row: 0, column: 0, lines: ["科目:甲・乙", "教員:丙", "教室:戊"])]),
        one("labels-folded", [], extra: folded()), one("labels-folded-whole", [], extra: folded(whole: true)), one("labels-folded-empty", [], extra: folded(teacher: "")), one("labels-folded-no-subject", [], extra: folded(subject: "")),
        one("labels-folded-wide", [], extra: folded() + [Extra(text: "続き", x: 122, y: 89)]), one("labels-folded-between", [], extra: folded(shift: 5)),
        one("labels-folded-note", [], extra: folded() + [Extra(text: "注", x: 102, y: 118, step: 2)]), one("labels-folded-parallel", [], extra: folded(subject: "甲・乙", teacher: "丙・丁")),
        one("missing-teacher", [Cell(row: 0, column: 0, lines: ["架空科目甲", "", "架空室丙"])]),
        one("missing-room", [Cell(row: 0, column: 0, lines: ["架空科目甲", "架空教員乙"])]),
        one("missing-subject", [Cell(row: 0, column: 0, lines: ["", "架空教員乙", "架空室丙"])]),
        one("subject-only", [Cell(row: 0, column: 0, lines: ["架空科目甲"])]),
        one("between-roles", [Cell(row: 0, column: 0, lines: ["架空科目甲", "架空教員乙"], pitch: 15)]),
        one("four-lines", [Cell(row: 0, column: 0, lines: ["架空科目甲", "架空教員乙", "架空室丙", "備考"], pitch: 8)]),
        one("parallel", [Cell(row: 0, column: 0, lines: ["科甲・科乙", "教甲・教乙", "室甲・室乙"]), Cell(row: 1, column: 1, lines: ["科甲･科乙", "教甲・教乙", "室甲・"])]),
        one("parallel-no-subject", [Cell(row: 0, column: 0, lines: ["・科乙", "教甲・教乙", "室甲・室乙"])]),
        one("parallel-two-roles", [Cell(row: 0, column: 0, lines: ["科甲・科乙", "教甲・教乙", "室甲"])]),
        one("parallel-one-role", [Cell(row: 0, column: 0, lines: ["科甲・科乙", "教甲", "室甲"])]),
        one("parallel-three", [Cell(row: 0, column: 0, lines: ["科甲・乙・丙", "教甲・乙・丙", "室甲・乙・丙"])]),
        one("merged", [Cell(row: 0, column: 0, lines: ["架空科目甲", "架空教員乙", "架空室丙"]), Cell(row: 2, column: 4, lines: labelled)], merged: [(0, 1), (2, 5), (2, 6)]),
        one("merged-days", [], merged: [(1, 8)]),
        one("divided", [Cell(row: 0, column: 0, lines: ["架空甲", "架空乙", "架空丙"], y: 2, pitch: 6), Cell(row: 0, column: 0, lines: ["架空丁", "架空戊", "架空己"], y: 24, pitch: 6)], cuts: [(0, 0, 22)]),
        one("divided-labels", [Cell(row: 0, column: 0, lines: labelled, y: 2, pitch: 6), Cell(row: 0, column: 0, lines: ["科目:丁", "教員:", "教室:戊"], y: 24, pitch: 6)], cuts: [(0, 0, 22)]),
        one("divided-mixed", [Cell(row: 0, column: 0, lines: ["架空甲", "架空乙", "架空丙"], y: 2, pitch: 6), Cell(row: 0, column: 0, lines: labelled, y: 24, pitch: 6)], cuts: [(0, 0, 22)]),
        one("divided-mixed-reversed", [Cell(row: 0, column: 0, lines: labelled, y: 2, pitch: 6), Cell(row: 0, column: 0, lines: ["架空甲", "架空乙", "架空丙"], y: 24, pitch: 6)], cuts: [(0, 0, 22)]),
        one("divided-same", [Cell(row: 0, column: 0, lines: ["架空甲", "架空乙", "架空丙"], y: 2, pitch: 6), Cell(row: 0, column: 0, lines: ["架空甲", "架空乙", "架空丙"], y: 24, pitch: 6)], cuts: [(0, 0, 22)]),
        one("fragments", [Cell(row: 0, column: 0, lines: ["架空科", "架空教員乙", "架空室丙"])], extra: [Extra(text: "目甲", x: 111, y: 88)]),
        one("fragments-overlap", [Cell(row: 0, column: 0, lines: ["架空科", "架空教員乙", "架空室丙"])], extra: [Extra(text: "目甲", x: 106, y: 88)]),
        one("spaces", [Cell(row: 0, column: 0, lines: ["架空 科目", "架空 教員", "室 A"])]),
        one("duplicate-glyph", [Cell(row: 0, column: 0, lines: ["架空科目甲", "架空教員乙", "架空室丙"])], extra: [Extra(text: "架", x: 20, y: 300), Extra(text: "架", x: 20, y: 300)]),
        one("note", [], extra: [Extra(text: "注:架空の表です。", x: 200, y: 400), Extra(text: "架空の欄外", x: 1705, y: 100)]),
        one("note-between", [], extra: [Extra(text: "架空", x: 97, y: 100)]),
        one("outside-page", [], extra: [Extra(text: "架空", x: 1746, y: 400)]),
    ]
    func titled(_ id: String, _ title: String, _ change: (inout Drawing) -> Void = { _ in }) { var page = weekPage(title: title, cells: [plain]); change(&page); cases.append(("title-" + id, .timetable, [page])) }
    titled("western", "2026年度 後期時間割"); titled("both", "令和8年度(2026年度) 前期時間割"); titled("different", "令和8年度 2027年度 前期"); titled("fullwidth", "令和８年度前期時間割")
    titled("roman", "令和Ⅷ年度 前期時間割"); titled("zero", "令和0年度 前期"); titled("long", "令和100年度 前期"); titled("none", "前期時間割"); titled("no-term", "令和8年度 時間割")
    titled("two-terms", "令和8年度 前期・後期"); titled("circled", "2026年度 前期 ②"); titled("spaces", "令和 8 年度 前 期 前期"); titled("math", "𝟐𝟎𝟐𝟔年度 前期")
    cases += [
        ("week-classes", .timetable, [weekPage(classes: [("1", ["1", "CN"]), ("2", ["CN", "ES", "IT"]), ("AI", ["1", "2"])], cells: [plain, Cell(row: 0, column: 0, lines: ["架空CN", "架空乙", "丙"])])]),
        ("week-unknown-class", .timetable, [weekPage(classes: [("1", ["1", "XX"])], cells: [plain])]),
        ("week-no-grade", .timetable, [weekPage(classes: [("", ["1", "2"])], cells: [plain])]),
        ("week-same-class", .timetable, [weekPage(classes: [("1", ["1", "1"])], cells: [plain])]),
        ("week-days-missing", .timetable, [weekPage(days: ["月", "火", "水", "木"], cells: [plain])]),
        ("week-days-repeated", .timetable, [weekPage(days: ["月", "火", "水", "木", "木"], cells: [plain])]),
        ("week-days-order", .timetable, [weekPage(days: ["金曜日", "火曜", "水", "木", "月"], cells: [plain])]),
        ("week-periods-missing", .timetable, [weekPage(cells: [plain], periods: 39)]),
        ("week-two-pages", .timetable, [weekPage(classes: [("1", ["1", "2"])], cells: [plain]), weekPage(classes: [("2", ["CN", "ES"])], cells: [plain])]),
        ("week-two-pages-same", .timetable, [weekPage(cells: [plain]), weekPage(cells: [plain])]),
        ("week-two-years", .timetable, [weekPage(cells: [plain]), weekPage(title: "令和9年度 前期", classes: [("2", ["CN"])], cells: [plain])]),
    ]
    let rows = ["架空科目甲", "架空教員乙", "架空室丙"]
    cases += [
        ("day-ordered", .timetable, week { [Cell(row: $0, column: $0, lines: rows)] }),
        ("day-labels", .timetable, week { _ in [Cell(row: 0, column: 0, lines: labelled), Cell(row: 3, column: 7, lines: ["教員:", "科目:架空甲", "教室:架空丙"]), Cell(row: 4, column: 1, lines: rows)] }),
        ("day-labels-no-subject", .timetable, week { _ in [Cell(row: 0, column: 0, lines: ["科目:", "教員:架空乙", "教室:架空丙"])] }),
        ("day-two-lines", .timetable, week { _ in [Cell(row: 0, column: 0, lines: ["架空科目甲", "架空教員乙"])] }),
        ("day-parallel", .timetable, week { _ in [Cell(row: 0, column: 0, lines: ["科甲・科乙", "教甲・教乙", "室甲・室乙"])] }),
        ("day-slash", .timetable, week { _ in [Cell(row: 0, column: 0, lines: ["科甲/科乙", "教甲", "室甲"])] }),
        ("day-touching", .timetable, week { _ in [Cell(row: 0, column: 0, lines: rows, pitch: 3)] }),
        ("day-wide-gap", .timetable, week { _ in [Cell(row: 0, column: 0, lines: ["架   空", "乙", "丙"], step: 4)] }),
        ("day-spaces", .timetable, week { _ in [Cell(row: 0, column: 0, lines: ["架空 甲", "架空 乙", "丙"])] }),
        ("day-missing-page", .timetable, Array(week { _ in [Cell(row: 0, column: 0, lines: rows)] }.prefix(4))),
        ("day-repeated", .timetable, week { _ in [Cell(row: 0, column: 0, lines: rows)] } + [dayPage("金")]),
        ("day-missing-class", .timetable, ["月", "火", "水", "木", "金"].map { dayPage($0, classes: Array(allClasses.dropLast()), cells: [Cell(row: 0, column: 0, lines: rows)]) }),
        ("day-missing-class-labels", .timetable, ["月", "火", "水", "木", "金"].map { dayPage($0, classes: Array(allClasses.dropLast()), cells: [Cell(row: 0, column: 0, lines: labelled)]) }),
        ("day-unknown-class", .timetable, ["月", "火", "水", "木", "金"].map { dayPage($0, classes: allClasses.dropLast() + ["XX"], cells: [Cell(row: 0, column: 0, lines: rows)]) }),
        ("day-same-class", .timetable, [dayPage("月", classes: ["1-1", "1-1"])]),
        ("day-two-days", .timetable, [dayPage("月", extra: [Extra(text: "火", x: 300, y: 48)])]),
        ("day-no-day", .timetable, [dayPage("休")]),
        ("day-open", .timetable, [dayPage("月", openEdge: true)]),
        ("day-two-years", .timetable, [dayPage("月"), dayPage("火", title: "令和9年度 前期")]),
    ]
    let pair = ["1・2時限連続8:00~9:20"], subject = ["架空科目甲", "架空教員乙", "架空教室丙"]
    func exam(_ id: String, _ pages: [Drawing]) { cases.append(("exam-" + id, .exam, pages)) }
    func noted(_ page: Drawing, _ text: String, _ x: Double, _ y: Double) -> Drawing { var d = page; d.write(text, x, y); return d }
    exam("plain", [examPage()]); exam("pair", [examPage(clocks: pair)]); exam("merged", [examPage(clocks: pair, lessons: [(0, 0, 1, subject)], withoutRule: 130)])
    exam("merged-derived", [examPage(lessons: [(0, 0, 1, subject)], withoutRule: 130)]); exam("merged-other", [examPage(clocks: ["2・3時限連続9:00~10:20"], lessons: [(0, 0, 1, subject)], withoutRule: 130)])
    exam("classes", [examPage(classes: ["1-1", "3_IT", "2年"], clocks: pair, lessons: [(0, 0, 1, subject), (1, 1, 6, ["架空CN", "架空教員乙", "丙"]), (2, 0, 3, ["科目:甲", "教員:乙", "教室:"])])])
    exam("pages", [examPage(classes: ["3-IT"], clocks: pair), examPage(classes: ["4-IT"], clocks: pair)]); exam("pages-days", [examPage(labels: ["4月1日"]), examPage(labels: ["4月2日", "4月3日(金)"])])
    exam("pages-same", [examPage(), examPage()]); exam("pages-other-pair", [examPage(classes: ["3-IT"], clocks: pair), examPage(classes: ["4-IT"], clocks: ["1・2時限連続8:00~9:30"])])
    exam("pages-other-clock", [examPage(classes: ["3-IT"]), examPage(classes: ["4-IT"], clocks: ["1時限目8:10~8:40"])]); exam("pages-no-pair", [examPage(classes: ["3-IT"], clocks: pair), examPage(classes: ["4-IT"])])
    exam("pages-derived", [examPage(classes: ["3-IT"], lessons: [(0, 0, 1, subject)], withoutRule: 130), examPage(classes: ["4-IT"], lessons: [(0, 0, 1, subject)], withoutRule: 130)])
    exam("declared", [noted(examPage(), "全1ページ", 400, 20)]); exam("declared-other", [noted(examPage(), "全2ページ", 400, 20)]); exam("declared-wide", [noted(examPage(), "全２ページ", 400, 630)])
    exam("note", [noted(examPage(), "架空の備考", 400, 600)]); exam("note-inside", [noted(examPage(), "架空", 88, 200)]); exam("unknown-class", [examPage(classes: ["3-XX"])]); exam("department", [examPage(classes: ["1-CN"])])
    for clock in ["1・2・3時限連続8:00~9:40", "11時限目8:00~8:40", "1時限目8:00~8:40:30", "2・1時限連続8:00~9:20", "5・7時限連続8:00~9:20", "3・3時限連続8:00~9:20", "1時限目25:00~26:00", "1時限目9:00~8:00", "1時限目8:00〜8:40", "1時限目8:00～8:40", "1時限目 8:00~8:40", "1時限目8:00~8:40・2時限目9:00~9:40", "1・2時限連続8:00~9:20 3・4時限連続10:00~11:20"] {
        exam("clock-" + clock, [examPage(clocks: [clock])])
    }
    for label in ["４月１日（水）", "4月1日(木)", "4月1日~3日", "4月1日午前", "4月31日", "1月5日(火)", "4月1日水曜"] { exam("date-" + label, [examPage(labels: [label, "4月2日(木)"])]) }
    exam("date-note", [examPage(extra: "取消")]); exam("two-lines", [examPage(lessons: [(0, 0, 1, subject), (0, 0, 2, ["架空科目甲", "架空教員乙"])])]); exam("five-lines", [examPage(lessons: [(0, 0, 1, ["甲", "乙", "丙", "丁"])])])
    let middle = [1, 4, 7, 10, 13, 16]
    func back(_ id: String, _ page: Drawing) { cases.append(("return-" + id, .return, [page])) }
    let filler = [(4, 0, ["架空科目A", "架空教員A", "架空室A"]), (0, 4, ["架空科目D", "架空教員D", "架空室D"]), (0, 12, ["架空科目E", "架空教員E", "架空室E"])]
    for bands in [true, false] {
        let kind = bands ? "merged" : "ruled"
        back(kind, returnPage(labelRows: middle, bands: bands, fixed: filler)); back(kind + "-first", returnPage(labelRows: [0, 3, 6, 9, 12, 15], bands: bands, fixed: filler))
        back(kind + "-uneven", returnPage(labelRows: middle, bands: bands, heights: (0..<17).map { $0 < 3 ? 60.0 : 15.0 }, fixed: filler))
        back(kind + "-ordinary", returnPage(labelRows: middle, bands: bands))
    }
    back("other-grade", returnPage(labelRows: [1, 4, 9, 11, 13, 16], bands: false, fixed: filler)); back("missing-rule", returnPage(labelRows: middle, bands: true, droppedRule: 6, fixed: filler))
    back("header-band", returnPage(labelRows: middle, bands: true, header: ["1コマ目", "2コマ"], fixed: filler)); back("extra-note", noted(returnPage(labelRows: middle, bands: true, fixed: filler), "架空の備考", 900, 850))
    back("two-notes", noted(returnPage(labelRows: middle, bands: true, fixed: filler), "通常の授業日どおりの授業時間", 900, 850))
    back("edges", returnPage(labelRows: middle, bands: true, fixed: filler, cleanEdges: true)); back("edges-ruled", returnPage(labelRows: middle, bands: false, fixed: filler, cleanEdges: true))
    // Labels folded over two rows: only the recovery can tell the roles apart.
    var folded = returnPage(labelRows: middle, bands: true, heights: [60] + Array(repeating: 25, count: 16), fixed: filler, cleanEdges: true)
    for (text, x, y) in [("科", 143.0, 124.0), ("目:", 143, 131), ("架空科目Z", 155, 131), ("教", 143, 141), ("員:", 143, 148), ("架空教員Y", 155, 148), ("教", 143, 158), ("室:", 143, 165), ("架空室X", 155, 165)] { folded.write(text, x, y) }
    back("folded", folded)
    back("western", returnPage(labelRows: middle, bands: true, fixed: filler, cleanEdges: true, title: "2026年度 試験返却時間割"))
    return cases
}

// A canonical text of the whole result. The Windows tests write the same text, and only its hash is stored.
private func number(_ value: Double) -> String { String(Int((value * 1000).rounded())) }
private func box(_ b: RecoveryBox) -> String { [b.x, b.y, b.width, b.height].map(number).joined(separator: ",") }
private func region(_ r: RecoveryHeaderRegion?) -> String { r.map { "\($0.page)/\(box($0.box))/\($0.axis.rawValue)" } ?? "-" }
private func ids(_ value: [String]) -> String { value.joined(separator: ",") }
private func map(_ name: String, _ value: [String: [String]]) -> [String] { value.sorted { $0.key < $1.key }.map { "\(name) \($0.key)=\(ids($0.value))" } }
private func clockText(_ b: RecoveryClockBinding) -> String { "\(b.page)/\(box(b.box))/\(b.day)/\(b.spanStart)-\(b.spanEnd)/\(ids(b.periodHeaderIds))/\(b.derivedSpan ? "-" : region(b.periodRegion))/\(b.commonScope)/\(b.derivedSpan)" }
private func recoveryText(_ d: RecoveryDocument, _ r: RecoveryResult) -> String {
    var out = ["D \(d.kind.rawValue) \(d.schoolYear) \(d.term ?? "-") \(ids(d.classes)) \(ids(d.days)) \(d.requiredSlots.count)"]
    out += d.sources.map { "S \($0.id) \($0.cellId) \($0.page) [\($0.text)] \(box($0.box)) \($0.sourceLine ?? -1) \($0.sourceOrder ?? -1)" }
    for c in d.cells {
        out.append("C \(c.id) \(c.page) \(box(c.box)) " + c.slots.map { "\($0.className)/\($0.day)/\($0.period)" }.joined(separator: ",") + " \(ids(c.sourceIds)) \(ids(c.blankFields)) \(c.confirmedEmpty) \(c.parallelCount) \(c.bindingMode.rawValue)")
        out.append("H \(ids(c.classHeaderIds)) \(ids(c.dayHeaderIds)) \(ids(c.periodHeaderIds)) \(region(c.classRegion)) \(region(c.dayRegion)) " + c.periodRegions.sorted { $0.key < $1.key }.map { "\($0.key)=\(region($0.value))" }.joined(separator: ";"))
        out += c.lessonBindings.map { "B \(ids($0.subject)) \(ids($0.teacher)) \(ids($0.room))" }
        out += c.roleScopes.map { "L \($0.lessonIndex) \($0.role.rawValue) \($0.page) \(box($0.box)) \(ids($0.labelSourceIds)) \(region($0.labelRegion)) \($0.emptyVerified)" }
        out += c.parallelSeparators.sorted { $0.key < $1.key }.map { "P \($0.key)=\($0.value)" }
        if let proof = c.orderedRowProof { out.append("O \(proof.version) \(ids(proof.sourceIds)) " + proof.rows.map { row in row.map { "\($0.text)@\(box($0.box))/\($0.sourceLine ?? -1)/\($0.sourceOrder ?? -1)" }.joined(separator: ";") }.joined(separator: "|")) }
    }
    out.append("Y \(ids(d.yearEvidence)) \(ids(d.termEvidence)) \(ids(d.timeEvidence)) \(ids(d.normalTimeNoteEvidence)) \(ids(d.commonClockEvidence)) \(d.explicitSpanTimeKeys.map(ids) ?? "-")")
    out += map("day", d.dayEvidence) + map("class", d.classEvidence) + map("period", d.periodEvidence) + map("clock", d.clockEvidence)
    out += (d.times.sorted { $0.key < $1.key } + d.spanTimes.sorted { $0.key < $1.key }).map { "T \($0.key)=\($0.value)" }
    out += d.clockBindings.sorted { $0.key < $1.key }.map { "K \($0.key)=\(clockText($0.value))" }
    out += d.clockReplicas.sorted { $0.key < $1.key }.map { "M \($0.key)=" + $0.value.map(clockText).joined(separator: ";") }
    out += d.commonClockRegions.sorted { $0.key < $1.key }.map { "G \($0.key)=\(region($0.value))" }
    out += d.annotations.map { "A \($0.page) \(box($0.box)) \(ids($0.sourceIds)) \(box($0.tableBox))" }
    for c in r.cells {
        out.append("R \(c.cellId) \(c.state.rawValue)")
        for l in c.lessons { out.append([l.subject, l.teacher, l.room].map { "\($0.state.rawValue)[\($0.value)]\(ids($0.evidence))" }.joined(separator: " ") + " \(ids(l.dateEvidence)) \(ids(l.periodEvidence))") }
    }
    return out.joined(separator: "\n") + "\n"
}

private func recover(_ pages: [Drawing], _ kind: RecoveryDocumentKind) throws -> (RecoveryDocument, RecoveryResult)? {
    let doc: RecoveryDocument
    do { doc = try RecoveryDocumentBuilder.build(pages.map(\.page), kind: kind, hash: String(repeating: "a", count: 64)) }
    catch is RecoveryStructurePreparation { return nil }
    var cells: [RecoveredCell] = []
    for cell in doc.cells {
        if cell.confirmedEmpty { cells.append(RecoveredCell(cellId: cell.id, state: .empty, lessons: [])); continue }
        guard let value = RecoveryRules.recover(doc, cell) else { return nil }
        cells.append(value)
    }
    return (doc, RecoveryResult(pdfHash: doc.pdfHash, kind: kind, schoolYear: doc.schoolYear, term: doc.term, cells: cells, metadata: RecoveryMetadata(provider: "rule", modelId: "rules", modelVersion: "3", runtimeVersion: "3", promptVersion: "1",
        recoverySchemaVersion: RecoveryValidator.schemaVersion, validatorVersion: RecoveryValidator.version, osVersion: "reference")))
}

private typealias Change = (inout RecoveryDocument, inout RecoveryResult) -> Void
/// One damaged fact at a time. The Windows tests apply the change of the same name.
private func mutations() -> [(String, Change)] {
    func cell(_ d: RecoveryDocument) -> Int { d.cells.firstIndex { !$0.confirmedEmpty }! }
    func out(_ r: RecoveryResult) -> Int { r.cells.firstIndex { !$0.lessons.isEmpty }! }
    return [
        ("none", { _, _ in }), ("year", { d, _ in d.schoolYear += 1 }), ("year-both", { d, r in d.schoolYear += 1; r.schoolYear += 1 }), ("term", { d, r in d.term = "後期"; r.term = "後期" }), ("hash", { d, _ in d.pdfHash = "A" }),
        ("result-hash", { _, r in r.pdfHash = String(repeating: "b", count: 64) }), ("version", { _, r in r.metadata.validatorVersion = 8 }), ("class-removed", { d, _ in d.classes.removeLast() }), ("day-removed", { d, _ in d.days.removeLast() }),
        ("slot-removed", { d, _ in d.requiredSlots.removeLast() }), ("cell-removed", { d, r in let id = d.cells.removeLast().id; r.cells.removeAll { $0.cellId == id } }), ("cell-repeated", { d, _ in d.cells.append(d.cells[0]) }),
        ("result-removed", { _, r in r.cells.removeLast() }), ("result-repeated", { _, r in r.cells.append(r.cells[0]) }), ("source-text", { d, _ in let id = d.cells[cell(d)].sourceIds[0]; d.sources[d.sources.firstIndex { $0.id == id }!].text = "別" }),
        ("source-moved", { d, _ in let id = d.cells[cell(d)].sourceIds[0]; d.sources[d.sources.firstIndex { $0.id == id }!].box.x = 1 }), ("source-removed", { d, _ in let id = d.cells[cell(d)].sourceIds[0]; d.sources.removeAll { $0.id == id } }),
        ("source-owner", { d, _ in let id = d.cells[cell(d)].sourceIds[0]; d.sources[d.sources.firstIndex { $0.id == id }!].cellId = "" }), ("source-order", { d, _ in d.sources.reverse() }),
        ("source-added", { d, _ in d.sources.append(RecoverySource(id: "new", cellId: "", page: 1, text: "架空", box: d.sources[0].box)) }), ("source-id", { d, _ in d.sources.append(d.sources[0]) }),
        ("empty-false", { d, _ in d.cells[cell(d)].confirmedEmpty = true }), ("empty-text", { d, r in let i = d.cells.firstIndex { $0.confirmedEmpty }!; r.cells[i] = RecoveredCell(cellId: d.cells[i].id, state: .present, lessons: r.cells[out(r)].lessons) }),
        ("lesson-empty", { _, r in let i = out(r); r.cells[i].state = .empty; r.cells[i].lessons = [] }), ("lesson-text", { _, r in r.cells[out(r)].lessons[0].subject.value = "別" }), ("lesson-space", { _, r in r.cells[out(r)].lessons[0].subject.value += " " }),
        ("lesson-swapped", { _, r in let i = out(r), s = r.cells[i].lessons[0].subject; r.cells[i].lessons[0].subject = r.cells[i].lessons[0].teacher; r.cells[i].lessons[0].teacher = s }),
        ("lesson-room", { _, r in r.cells[out(r)].lessons[0].room = RecoveryField(state: .empty, value: "", evidence: []) }), ("lesson-repeated", { _, r in let i = out(r); r.cells[i].lessons.append(r.cells[i].lessons[0]) }),
        ("lesson-long", { _, r in r.cells[out(r)].lessons[0].subject.value = String(repeating: "別", count: 1025) }), ("lesson-date", { _, r in r.cells[out(r)].lessons[0].dateEvidence = [] }), ("lesson-period", { _, r in r.cells[out(r)].lessons[0].periodEvidence = r.cells[out(r)].lessons[0].dateEvidence }),
        ("cell-box", { d, _ in d.cells[cell(d)].box.width += 60 }), ("cell-page", { d, _ in d.cells[cell(d)].page = 2 }), ("cell-class", { d, _ in d.cells[cell(d)].classRegion = nil }), ("cell-day-region", { d, _ in d.cells[cell(d)].dayRegion!.box.x += 9000 }),
        ("cell-period", { d, _ in d.cells[cell(d)].periodHeaderIds = [] }), ("cell-slot", { d, _ in d.cells[cell(d)].slots[0].period = 7 }), ("parallel-count", { d, _ in d.cells[cell(d)].parallelCount = 2 }), ("bindings-removed", { d, _ in d.cells[cell(d)].lessonBindings = [] }),
        ("scope-removed", { d, _ in if !d.cells[cell(d)].roleScopes.isEmpty { d.cells[cell(d)].roleScopes.removeLast() } }), ("scope-role", { d, _ in if !d.cells[cell(d)].roleScopes.isEmpty { d.cells[cell(d)].roleScopes[0].role = .room } }),
        ("scope-box", { d, _ in let i = cell(d); if !d.cells[i].roleScopes.isEmpty { d.cells[i].roleScopes[0].box = d.cells[i].roleScopes[1].box } }), ("separator-removed", { d, _ in d.cells[cell(d)].parallelSeparators["room"] = nil }),
        ("proof-version", { d, _ in d.cells[cell(d)].orderedRowProof?.version = 2 }), ("proof-row", { d, _ in d.cells[cell(d)].orderedRowProof?.rows[0].removeLast() }),
        ("year-evidence", { d, _ in d.yearEvidence = [] }), ("term-evidence", { d, _ in d.termEvidence = d.yearEvidence }), ("day-evidence", { d, _ in d.dayEvidence[d.days[0]] = d.dayEvidence[d.days[1]] }), ("class-evidence", { d, _ in d.classEvidence[d.classes[0]] = nil }),
        ("period-evidence", { d, _ in d.periodEvidence["1"] = d.periodEvidence["2"] }), ("annotation-removed", { d, _ in if !d.annotations.isEmpty { d.annotations.removeLast() } }), ("annotation-inside", { d, _ in if !d.annotations.isEmpty { d.annotations[0].box = d.cells[0].box } }),
        ("span-keys", { d, _ in d.explicitSpanTimeKeys = ["x"] }), ("time-changed", { d, _ in if let key = d.times.keys.min() { d.times[key] = "06:00〜06:30" } }), ("time-removed", { d, _ in if let key = d.times.keys.max() { d.times[key] = nil } }),
        ("time-order", { d, _ in if let key = d.times.keys.min() { d.times[key] = "09:00〜08:00" } }), ("clock-evidence", { d, _ in if let key = d.times.keys.min() { d.clockEvidence[key] = [] } }), ("clock-binding", { d, _ in if let key = d.times.keys.min() { d.clockBindings[key] = nil } }),
        ("clock-day", { d, _ in if let key = d.times.keys.min() { d.clockBindings[key]!.day = "2026-04-09" } }), ("clock-region", { d, _ in if !d.commonClockRegions.isEmpty { d.commonClockRegions["1"] = nil } }), ("span-time", { d, _ in if let key = d.spanTimes.keys.min() { d.spanTimes[key] = "06:00〜09:00" } }),
        ("span-removed", { d, _ in if let key = d.spanTimes.keys.min() { d.spanTimes[key] = nil } }), ("span-binding", { d, _ in if let key = d.spanTimes.keys.min() { d.clockBindings[key]!.derivedSpan.toggle() } }), ("note-removed", { d, _ in d.normalTimeNoteEvidence = [] }), ("time-evidence", { d, _ in d.timeEvidence = [] }),
        ("replica-removed", { d, _ in if let key = d.clockReplicas.keys.min() { d.clockReplicas[key] = nil } }),
    ]
}

func exportRecoveryCases() throws -> [[String: Any]] {
    var output: [[String: Any]] = []
    let damaged: Set<String> = ["week-parallel", "week-labels", "week-missing-room", "week-note", "day-ordered", "exam-merged", "exam-merged-derived", "exam-pages", "return-edges"]
    for (id, kind, pages) in recoveryPages() {
        var expected: [String: Any]
        do {
            if let (doc, result) = try recover(pages, kind) {
                let text = recoveryText(doc, result)
                if let folder = ProcessInfo.processInfo.environment["RECOVERY_TEXT"] { try text.write(toFile: folder + "/" + id.replacingOccurrences(of: "/", with: "_") + ".txt", atomically: true, encoding: .utf8) }
                let errors = RecoveryValidator.validate(doc, result).errors.sorted()
                expected = ["hash": SHA256.hash(data: Data(text.utf8)).map { String(format: "%02x", $0) }.joined(), "errors": errors, "cells": doc.cells.count, "sources": doc.sources.count]
                if errors.isEmpty {
                    let halves = ["2026-04-06", "2026-10-05"].map { SchoolDataPeriod(day: SchoolDate(iso8601: $0)!) }
                    expected["periods"] = halves.map { RecoveryConversion.matchesPeriod(doc, $0) }
                    if let period = halves.first(where: { RecoveryConversion.matchesPeriod(doc, $0) }) {
                        let preview = RecoveryPreview(document: doc, result: result, source: RecoverySelectedSource(kind: kind, url: URL(fileURLWithPath: "/"), digest: doc.pdfHash, originalName: "fictional.pdf", storedName: "", period: period))
                        if kind == .timetable {
                            let analysis = try RecoveryConversion.timetable(preview)
                            expected["term"] = analysis.term!
                            expected["lessons"] = analysis.lessons.map { "\($0.className) \($0.sourceClassName ?? "-") \($0.weekday) \($0.period) \($0.page) [\($0.sourceText.replacingOccurrences(of: "\n", with: "|"))]" }
                        } else {
                            let s = try RecoveryConversion.special(preview)
                            expected["dedicated"] = s.dedicatedTimeDate ?? "-"
                            expected["times"] = s.periodTimes.sorted { $0.key < $1.key }.map { "\($0.key)=\($0.value)" }; expected["spans"] = (s.consecutiveTimes ?? [:]).sorted { $0.key < $1.key }.map { "\($0.key)=\($0.value)" }
                            expected["scopes"] = s.scopes!.map { "\($0.page) \($0.classes.joined(separator: ",")) \($0.dates.joined(separator: ","))" }
                            expected["lessons"] = s.lessons.map { "\($0.date) \($0.className) \($0.sourceClassName ?? "-") \($0.period) \($0.spanStart)-\($0.spanEnd) \($0.timeRange ?? "-") \($0.page) [\($0.lines.joined(separator: "|"))]" }
                        }
                    }
                    if damaged.contains(id) {
                        var changed: [String: [String]] = [:]
                        for (name, change) in mutations() { var d = doc, r = result; change(&d, &r); changed[name] = RecoveryValidator.validate(d, r).errors.sorted() }
                        expected["damaged"] = changed
                    }
                }
            } else { expected = ["error": "unresolved"] }
        } catch let error as PDFParseError { expected = ["error": "\(error.code.rawValue) \(error.stage?.diagnosticCode ?? "none")"] }
        output.append(["id": id, "kind": kind.rawValue, "pages": pages.map(\.json), "expected": expected])
    }
    return output
}
