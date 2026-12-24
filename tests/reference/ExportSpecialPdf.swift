import Foundation

// Completely fictional exam and exam-return pages. A page is stored as drawing commands, one per line:
//   W <tab> text <tab> x <tab> y <tab> step    one glyph per character
//   L <tab> x1 <tab> y1 <tab> x2 <tab> y2      one rule
// The Windows tests replay the same commands, so both parsers read identical geometry.
struct Drawing {
    var commands: [String] = []
    let ordered: Bool
    let height: Double
    let size: (Double, Double)
    init(ordered: Bool, height: Double, size: (Double, Double)) { self.ordered = ordered; self.height = height; self.size = size }
    mutating func write(_ text: String, _ x: Double, _ y: Double, _ step: Double = 3) { commands.append("W\t\(text)\t\(x)\t\(y)\t\(step)") }
    mutating func line(_ x1: Double, _ y1: Double, _ x2: Double, _ y2: Double) { commands.append("L\t\(x1)\t\(y1)\t\(x2)\t\(y2)") }
    var page: PDFPageLayout {
        var glyphs: [PDFGlyph] = [], lines: [PDFRule] = [], line = 0, order = 0
        for command in commands {
            let f = command.components(separatedBy: "\t")
            if f[0] == "L" { lines.append(PDFRule(x1: Double(f[1])!, y1: Double(f[2])!, x2: Double(f[3])!, y2: Double(f[4])!)); continue }
            let step = Double(f[4])!
            for (i, c) in f[1].enumerated() {
                glyphs.append(PDFGlyph(text: String(c), x: Double(f[2])! + Double(i) * step, y: Double(f[3])!, width: step, height: height,
                                       sourceLine: ordered ? line : nil, sourceOrder: ordered ? order : nil))
                order += 1
            }
            line += 1
        }
        return PDFPageLayout(width: size.0, height: size.1, glyphs: glyphs, lines: lines)
    }
    var json: [String: Any] { ["ordered": ordered, "glyphHeight": height, "width": size.0, "height": size.1, "draw": commands.joined(separator: "\n")] }
}

func examPage(classes: [String] = ["3-IT"], labels: [String] = ["4月1日", "4月2日"], extra: String? = nil, clocks: [String]? = nil,
                      lessons: [(column: Int, row: Int, period: Int, lines: [String])]? = nil, withoutRule: Double? = nil) -> Drawing {
    let right = 90 + Double(classes.count) * 240, bottom = 170 + Double(labels.count) * 45
    var d = Drawing(ordered: true, height: 4, size: (max(850, right + 20), 650))
    d.write("令和8年度 試験時間割", 20, 20)
    for (column, name) in classes.enumerated() {
        d.write(name, 170 + Double(column) * 240, 110)
        for period in 0..<6 { d.write(String(period + 1), 108 + Double(column * 6 + period) * 40, 150) }
    }
    for i in 0...classes.count * 6 where withoutRule != 90 + Double(i) * 40 { d.line(90 + Double(i) * 40, 170, 90 + Double(i) * 40, bottom) }
    d.line(0, 170, 0, bottom)
    for i in 0...labels.count { d.line(0, 170 + Double(i) * 45, right, 170 + Double(i) * 45) }
    for (row, label) in labels.enumerated() { d.write(label, 6, 182 + Double(row) * 45, 2.5) }
    if let extra { d.write(extra, 60, 200, 2.5) }
    let placed = lessons ?? classes.indices.flatMap { column in labels.indices.map { (column, $0, 1, ["架空科目甲", "架空教員乙", "架空教室丙"]) } }
    for lesson in placed {
        let x = 94 + Double(lesson.column) * 240 + Double(lesson.period - 1) * 40, y = 182 + Double(lesson.row) * 45
        for (i, text) in lesson.lines.enumerated() { d.write(text, x, y + Double(i) * 9) }
    }
    for (i, clock) in (clocks ?? []).enumerated() { d.write(clock, 300, 480 + Double(i) * 16) }
    for p in 1...6 where !(clocks ?? []).contains(where: { $0.hasPrefix("\(p)時限目") }) { d.write("\(p)時限目\(p + 7):00~\(p + 7):40", 20, 480 + Double(p) * 16) }
    return d
}

/// Seventeen class rows. `bands` draws merged grade cells; otherwise every row is ruled across the grade column.
func returnPage(labelRows: [Int], bands: Bool, heights: [Double] = Array(repeating: 25, count: 17), header: [String]? = nil,
                        lessons: [(row: Int, column: Int, lines: [String])] = [], droppedRule: Int? = nil,
                fixed: [(row: Int, column: Int, lines: [String])] = [(4, 0, ["架空科目A", "架空教員A"]), (0, 4, ["架空科目D"]), (0, 12, ["架空科目E"])], cleanEdges: Bool = false, title: String = "令和8年度 試験返却時間割") -> Drawing {
    var d = Drawing(ordered: false, height: 4, size: (1800, 1000))
    d.write(title, 20, 20, 4)
    for day in 0..<5 {
        d.write("4/\(day + 1)", 150 + Double(day) * 320, 70, 4)
        for period in 0..<8 { d.write(String(period + 1), 150 + Double(day * 8 + period) * 40, 100, 4) }
    }
    let band = header == nil ? 0.0 : 20.0
    var tops = [120 + band]
    for h in heights { tops.append(tops.last! + h) }
    let names = ["1", "2", "3"] + (2...5).flatMap { _ in ["CN", "ES", "IT"] } + ["1", "2"], grades = ["1", "2", "3", "4", "5", "AI"]
    for (row, name) in names.enumerated() { d.write(name, 124, (tops[row] + tops[row + 1]) / 2, 4) }
    for (grade, row) in labelRows.enumerated() { d.write(grades[grade], 30, (tops[row] + tops[row + 1]) / 2, 4) }
    for i in 0...40 { d.line(140 + Double(i) * 40, !cleanEdges && (i == 5 || i == 13) ? tops[0] + heights[0] : 110, 140 + Double(i) * 40, tops[17]) }
    d.line(0, 110, 0, tops[17]); d.line(110, 110, 110, tops[17])
    if let header {
        // The class cell reaches up through this band; only the period columns are ruled below it.
        d.line(0, 120, 1740, 120); d.line(140, tops[0], 1740, tops[0])
        for (i, text) in header.enumerated() { d.write(text, 144 + Double(i) * 320, 128, 4) }
    } else { d.line(0, 120, 1740, 120) }
    let starts: Set<Int> = [3, 6, 9, 12, 15]
    for i in 1...17 where i != droppedRule { d.line(bands && i != 17 && !starts.contains(i) ? 110 : 0, tops[i], 1740, tops[i]) }
    for lesson in lessons + fixed {
        for (i, text) in lesson.lines.enumerated() { d.write(text, 142 + Double(lesson.column) * 40, tops[lesson.row] + 3 + Double(i) * 6) }
    }
    d.write("4月1日の時間割は以下のとおりです。", 1300, 700, 4); d.write("4月2日~5日は通常の授業日どおりの授業時間です。", 1300, 720, 4)
    for (i, time) in ["7:00~7:40", "7:50~8:30", "8:40~9:20", "9:30~10:10", "10:30~11:10", "11:10~11:50", "12:00~12:40", "12:40~13:20"].enumerated() {
        d.write("\(i + 1)時限目\(time)", 20, 775 + Double(i) * 15, 4)
    }
    d.write("1・2時限連続7:00~8:25", 300, 775, 4)
    return d
}

func exportSpecialPdfCases() throws -> [[String: Any]] {
    func range(_ value: String?) -> Any { value.map { $0.replacingOccurrences(of: "〜", with: "～") as Any } ?? NSNull() }
    var output: [[String: Any]] = []
    func add(_ id: String, _ kind: SpecialScheduleKind, _ pages: [Drawing]) {
        let expected: [String: Any]
        do {
            let result = try SpecialScheduleParser.parse(pages.map(\.page), kind: kind, digest: "fictional", name: "fictional.pdf")
            let schedule = TimetableDaySchedule(timetable: nil, changes: nil, events: nil, specials: [result], includesChanges: true)
            var cards: [[String: Any]] = []
            for date in result.coveredDates {
                let day = SchoolDate(iso8601: date)!
                for name in Set(result.lessons.map(\.className)).sorted() {
                    for block in schedule.blocks(on: day, className: name, international: true) {
                        cards.append(["date": date, "className": name, "start": block.startPeriod, "end": block.endPeriod,
                                      "time": range(schedule.cardTime(block, on: day, className: name)),
                                      "active": schedule.activityMinuteRanges(block, on: day, className: name).map { [$0.lowerBound, $0.upperBound] as [Int] }.sorted { $0[0] < $1[0] }])
                    }
                }
            }
            expected = ["dates": result.coveredDates, "classes": result.coveredClasses, "dedicated": result.dedicatedTimeDate.map { $0 as Any } ?? NSNull(),
                "times": Dictionary(uniqueKeysWithValues: result.periodTimes.map { (String($0.key), range($0.value)) }),
                "consecutive": (result.consecutiveTimes ?? [:]).mapValues { range($0) }, "cards": cards,
                "lessons": result.lessons.map { ["date": $0.date, "className": $0.className, "period": $0.period, "spanStart": $0.spanStart, "spanEnd": $0.spanEnd,
                    "time": range($0.timeRange), "lines": $0.lines, "page": $0.page, "source": $0.sourceClassName.map { $0 as Any } ?? NSNull()] as [String: Any] }]
        } catch let error as PDFParseError {
            expected = ["error": error.stage?.label.components(separatedBy: "（")[1].components(separatedBy: "）")[0] ?? "none"]
        } catch { fatalError("Unexpected reference error") }
        output.append(["id": id, "kind": kind.rawValue, "pages": pages.map(\.json), "expected": expected])
    }
    let labels = ["4月1日", "４月１日（水）", "4月1日水", "4月1日水曜", "4月1日(水曜日)", "4月1日(木)", "4月1日木曜日", "4月1日~3日", "4月1日・3日", "4月1日(取消)", "4月1日午前", "4月31日", "1月5日(火)", "1月5日(水)", "1日"]
    for label in labels { add("exam-date-" + label, .exam, [examPage(labels: [label, "4月2日(木)"])]) }
    for extra in ["(水)", "(木)", "取消", "午前のみ"] { add("exam-date-separate-" + extra, .exam, [examPage(extra: extra)]) }
    for clocks in [["1時限目8:00~8:40"], ["1時限目8:00~8:40:30"], ["1時限目8:00~8:40.5"], ["1時限目8:00~8:40:備考"], ["1時限目8:00~8:40。"], ["1時限目8:00~8:400"], ["11時限目8:00~8:40"],
                   ["1時限目8:00~8:402時限目9:00~9:40"], ["1時限目8:00~8:40・2時限目9:00~9:40"], ["1時限目8:00~8:40・2・3時限連続9:00~10:30"], ["1・2・3時限連続8:00~9:40"], ["1･2･3時限連続8:00~9:40"], ["A・2・3時限連続9:00~10:30"], ["1・2時限連続8:00~9:20:30"], ["1・2時限連続9:20~8:00"], ["2・1時限連続8:00~9:20"], ["5・7時限連続8:00~9:20"]] {
        add("exam-clock-" + clocks[0], .exam, [examPage(clocks: clocks)])
    }
    let subject = ["架空科目甲", "架空教員乙", "架空教室丙"], other = ["架空科目丁", "架空教員乙", "架空教室丙"]
    let runs: [(String, [Int], [Int])] = [("pair", [1, 2], []), ("longer", [1, 2, 3], []), ("other-follows", [1, 2], [3]), ("single", [1], []), ("gap", [1, 3], []), ("four", [1, 2, 3, 4], [])]
    for (id, same, different) in runs {
        let lessons = same.map { (0, 0, $0, subject) } + different.map { (0, 0, $0, other) }
        add("exam-continuous-" + id, .exam, [examPage(clocks: ["1・2時限連続8:00~9:20", "1・4時限連続8:00~11:00"], lessons: lessons)])
    }
    add("exam-continuous-merged", .exam, [examPage(clocks: ["1・2時限連続8:00~9:20"], lessons: [(0, 0, 1, subject)], withoutRule: 130)])
    add("exam-departments", .exam, [examPage(classes: ["1-1", "1-2"], lessons: [(0, 0, 1, ["架空科目CN", "架空教員乙"]), (0, 0, 2, ["架空科目(ES)", "架空教員乙"]), (1, 0, 1, ["架空科目CNES", "架空教員乙"]),
        (1, 0, 2, ["CN・IT架空", "架空教員乙"]), (1, 1, 1, ["架空科目IT", "架空教員乙"]), (1, 1, 2, ["架空科目I", "架空教員乙"])])])
    let middle = [1, 4, 7, 10, 13, 16], first = [0, 3, 6, 9, 12, 15], last = [2, 5, 8, 11, 14, 16]
    let uneven = (0..<17).map { $0 < 3 ? 60.0 : 15.0 }
    for (id, rows) in [("middle", middle), ("first", first), ("last", last)] {
        for bands in [false, true] {
            add("return-\(id)-\(bands ? "merged" : "ruled")", .examReturn, [returnPage(labelRows: rows, bands: bands)])
            add("return-\(id)-\(bands ? "merged" : "ruled")-uneven", .examReturn, [returnPage(labelRows: rows, bands: bands, heights: uneven)])
        }
    }
    add("return-label-in-next-grade", .examReturn, [returnPage(labelRows: [1, 4, 9, 11, 13, 16], bands: false)])
    add("return-missing-rule", .examReturn, [returnPage(labelRows: middle, bands: true, droppedRule: 6)])
    add("return-header-band", .examReturn, [returnPage(labelRows: middle, bands: true, header: ["1コマ目", "2コマ", "1コマ目(午前)"])])
    add("return-header-band-one-day", .examReturn, [returnPage(labelRows: middle, bands: true, header: ["1コマ目"])])
    add("return-header-band-other-text", .examReturn, [returnPage(labelRows: middle, bands: true, header: ["備考", "連絡"])])
    let pair = (0...1).flatMap { column in [(7, column, ["架空科目A", "架空教員A"]), (7, column + 8, ["架空科目A", "架空教員A"])] }
    add("return-continuous", .examReturn, [returnPage(labelRows: middle, bands: true, lessons: pair)])
    return output
}
