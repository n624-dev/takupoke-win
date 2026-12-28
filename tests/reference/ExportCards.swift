import Foundation

// Fictional first-year weeks: the same lessons and changes in a homeroom and a department class.
private struct SeededNumbers {
    var state: UInt64
    mutating func next(_ limit: Int) -> Int {
        state = state &* 6364136223846793005 &+ 1442695040888963407
        return Int((state >> 33) % UInt64(limit))
    }
}
private let headers = ["学 年", "学科・クラス", "月日", "時限", "変更前", "変更後", "教員", "教室", "変更内容", "備考", "変更理由", "更新日"]
private func round6(_ value: Double) -> Double { (value * 1_000_000).rounded() / 1_000_000 }

func exportCardCases() throws -> [[String: Any]] {
    var random = SeededNumbers(state: 261)
    let day = SchoolDate(iso8601: "2026-04-06")!, parsed = Date(timeIntervalSince1970: 0)
    let subjects = ["架空科目A", "架空科目B", "架空科目C", "留 架空科目D"]
    return try (0..<180).map { index in
        let year = index % 3 != 1 ? 2032 : 2026
        let date = year == 2026 ? day : SchoolDate(iso8601: "2032-04-05")!
        let classes = [["1_1", "1_IT"], ["1_IT", "1_1"], ["1_1"], ["1_IT"]][index % 8 < 6 ? index % 2 : 2 + index % 2]
        let usesSpecials = index % 4 == 1
        var lessons = [PDFLesson](), special = [SpecialScheduleLesson]()
        for _ in 0..<(2 + random.next(7)) {
            let subject = subjects[random.next(4)], teacher = ["架空教員A", "架空教員B"][random.next(2)], room = ["", "架空室A"][random.next(2)]
            let start = 1 + random.next(7), length = 1 + random.next(3), page = 1 + random.next(2), shared = random.next(3)
            let both = shared < 2, own = random.next(2) == 0 ? "1_1" : "1_IT"
            for name in both ? ["1_1", "1_IT"] : [own] {
                // The same cell of the source, or two cells that only look alike.
                let source: String? = shared == 0 && name == "1_IT" ? "1_1" : nil
                for period in start..<min(9, start + length) {
                    if usesSpecials {
                        special.append(SpecialScheduleLesson(date: date.iso8601, className: name, period: period, spanStart: period, spanEnd: period,
                            timeRange: nil, lines: [subject, teacher, room], page: page, sourceClassName: source))
                    } else {
                        lessons.append(PDFLesson(className: name, weekday: date.schoolWeekday, period: period,
                            names: .init(subject: subject, teacher: teacher, room: room), sourceText: subject + teacher, page: page, sourceClassName: source))
                    }
                }
            }
        }
        let targets = ["全", "1", "IT", "1、IT"], periods = ["1", "2", "1,2", "3~5", "2,4", "7,8", "9"], kinds = ["休講", "補講", "変更", "教室変更"]
        func rows(_ count: Int) -> [[String]] {
            (0..<count).map { _ in
                ["1", targets[random.next(4)], date.iso8601, periods[random.next(7)], subjects[random.next(3)], subjects[random.next(4)],
                 "", "架空室B", kinds[random.next(4)], "", "", ""]
            }
        }
        let previousRows = [headers] + rows(1 + random.next(3)), currentRows = [headers] + rows(1 + random.next(3))
            // 「全」 of a year without class definitions keeps the previous rows of these periods.
            + (year == 2032 ? [["1", "全", date.iso8601, "1~8", subjects[0], "", "", "", "休講", "", "", ""]] : [])
        let normal = PDFAnalysis(kind: .timetable, sourceDigest: "fictional", sourceName: "fictional.pdf", parsedAt: parsed,
            schoolYear: year, term: "前期", lessons: lessons, events: [], notices: [])
        let previous = ChangeAnalysis(sourceDigest: "fictional-previous", sourceName: "fictional-previous.xlsx", defaultYear: year, parsedAt: parsed,
            resolution: try ChangeNormalizer.resolve(previousRows, defaultYear: year))
        var changes = ChangeAnalysis(sourceDigest: "fictional-current", sourceName: "fictional.xlsx", defaultYear: year, parsedAt: parsed,
            resolution: try ChangeNormalizer.resolve(currentRows, defaultYear: year))
        try changes.retainLastKnown(from: previous, check: {})
        let clocks = Dictionary(uniqueKeysWithValues: (1...8).map { ($0, String(format: "%02d:00〜%02d:50", 8 + $0, 8 + $0)) })
        let specials = !usesSpecials ? [] : [SpecialScheduleAnalysis(kind: .exam, sourceDigest: "fictional-exam", sourceName: "fictional.pdf", parsedAt: parsed,
            schoolYear: year, coveredDates: [date.iso8601], coveredClasses: ["1_1", "1_IT"], periodTimes: clocks, lessons: special, dedicatedTimeDate: nil)]
        let international = index % 5 != 0
        let schedule = TimetableDaySchedule(timetable: normal, changes: changes, events: nil, specials: specials, includesChanges: index % 7 != 0)
        let layout = TimetableSchedule.dayLayout(on: date, classes: classes, timetable: normal, changes: changes, includesChanges: index % 7 != 0,
            events: nil, specials: specials, visibility: .init(international: international))
        func subject(_ content: TimetableSchedule.GridBlock.Content) -> (String, String) {
            switch content {
            case .normal(let lesson): return ("normal", lesson.names.subject)
            case .special(let item): return ("special", item.lesson.subject)
            case .change(let change): return (change.retainedFrom == nil ? "change" : "retained", change.after_subject)
            }
        }
        let placements = layout.placements.map { item -> [String: Any] in
            let block = item.card.block, (kind, name) = subject(block.content)
            let times = Set(zip(item.card.blocks, item.card.classNames).map { schedule.cardTime($0.0, on: date, className: $0.1) })
            var related = [[String]]()
            if case .change(let change) = block.content {
                related = schedule.relatedChanges(for: change, on: date, classes: classes).map { [$0.displayClassName, $0.after_subject, $0.period, String($0.retainedFrom != nil)] }
            }
            return ["classes": item.card.classNames, "start": block.startPeriod, "end": block.endPeriod, "lane": item.lane,
                    "x": round6(item.startLane), "width": round6(item.laneSpan), "kind": kind, "subject": name, "international": item.card.isInternational,
                    "time": clock(times.count == 1 ? times.first! : nil), "related": related]
        }
        let specialInput = specials.map { source -> [String: Any] in
            ["kind": "exam", "schoolYear": year, "coveredDates": source.coveredDates, "coveredClasses": source.coveredClasses,
             "periodTimes": Dictionary(uniqueKeysWithValues: clocks.map { key, value -> (String, [String: String]) in
                let ends = value.components(separatedBy: "〜"); return (String(key), ["start": ends[0], "end": ends[1]]) }),
             "lessons": source.lessons.map { lesson -> [String: Any] in
                ["date": lesson.date, "className": lesson.className, "period": lesson.period, "spanStart": lesson.spanStart, "spanEnd": lesson.spanEnd,
                 "lines": lesson.lines, "page": lesson.page, "sourceClassName": lesson.sourceClassName.map { $0 as Any } ?? NSNull()] }]
        }
        return ["day": date.iso8601, "schoolYear": year, "classes": classes, "international": international, "includesChanges": index % 7 != 0,
                "timetable": try encoded(normal), "specials": specialInput, "previousRows": previousRows, "rows": currentRows,
                "laneCount": layout.laneCount, "emptyPeriods": layout.emptyPeriods(upTo: 9), "placements": placements,
                "examSubjects": schedule.examSubjects(on: date, classes: classes, visibility: .init(international: international)),
                "commonTimes": (1...9).map { clock(schedule.commonPeriodTime($0, days: [date], classes: classes, visibility: .init(international: international))) }]
    }
}
