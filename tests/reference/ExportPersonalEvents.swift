import Foundation

// Fictional calendar events. The layout values come from the original iOS rules.
private struct SeededNumbers {
    var state: UInt64
    mutating func next(_ limit: Int) -> Int {
        state = state &* 6364136223846793005 &+ 1442695040888963407
        return Int((state >> 33) % UInt64(limit))
    }
}
private func bounds(_ range: Range<Int>?) -> [Int] { range.map { [$0.lowerBound, $0.upperBound] } ?? [] }
private func round6(_ value: CGFloat) -> Double { (Double(value) * 1_000_000).rounded() / 1_000_000 }

func exportPersonalEventCases() -> [String: Any] {
    let day = SchoolDate(year: 2032, month: 12, day: 21)!, base = day.dateInJapan()!
    func event(_ id: String, _ title: String, _ span: PersonalEvent.Span) -> PersonalEvent {
        PersonalEvent(id: id, title: title, calendarTitle: "架空カレンダー", location: nil, span: span)
    }

    // The part of each event on a day, given as seconds from midnight or as days from it.
    let titles = ["架空の予定", "ｶ予定", "か\u{3099}予定", "が予定", "𠮷野の予定", "A予定", "a予定", "", "\u{FF21}予定"]
    var random = SeededNumbers(state: 254)
    var dayInputs: [[String: Any]] = [], events: [PersonalEvent] = []
    for index in 0..<160 {
        let title = titles[random.next(titles.count)], id = "e\(index)"
        if random.next(5) == 0 {
            let first = random.next(7) - 3, last = first + random.next(4)
            dayInputs.append(["id": id, "title": title, "first": first, "last": last])
            events.append(event(id, title, .allDay(first: day.addingDays(first)!, last: day.addingDays(last)!)))
        } else {
            let start = (random.next(4320) - 1440) * 60 + (random.next(3) == 0 ? random.next(60) : 0)
            let length = [0, 30, 60, 1, 2700, 5400, 86_400, 200_000, -60][random.next(9)]
            dayInputs.append(["id": id, "title": title, "start": start, "end": start + length])
            events.append(event(id, title, .timed(start: base.addingTimeInterval(Double(start)), end: base.addingTimeInterval(Double(start + length)))))
        }
    }
    for (index, seconds) in [(0, 0), (86_400, 86_400), (-60, 0), (-60, 1), (86_399, 86_400), (86_340, 90_000)].enumerated() {
        dayInputs.append(["id": "b\(index)", "title": "境目", "start": seconds.0, "end": seconds.1])
        events.append(event("b\(index)", "境目", .timed(start: base.addingTimeInterval(Double(seconds.0)), end: base.addingTimeInterval(Double(seconds.1)))))
    }
    let items = PersonalEventDay.items(events, on: day)
    let lesson = [530..<575, 580..<620]
    let dayExpected = items.map { item -> [String: Any] in
        ["id": item.event.id, "start": item.minutes?.lowerBound ?? -1, "end": item.minutes?.upperBound ?? -1, "overlaps": PersonalEventDay.overlaps(item, lesson)]
    }

    // Boxes over the rows of a week.
    let ordinary: [Range<Int>?] = [530, 575, 630, 675, 770, 815, 870, 915].map { $0..<($0 + 45) }
    let exam: [Range<Int>?] = [530..<590, 600..<660, 670..<730, nil, nil, 800..<860, 860..<900, nil]
    let shifted: [Range<Int>?] = [560, 600, 650, 690, 770, 810, 860, 900].map { $0..<($0 + 40) }
    let patterns: [[Range<Int>?]] = [ordinary, exam, shifted, Array(repeating: nil, count: 8)]
    let marks = [530, 575, 620, 630, 675, 720, 770, 815, 860, 870, 915, 960, 590, 600, 660, 0, 1440, 480, 1020, 1080, 745, 730]
    var cases: [[String: Any]] = []
    for index in 0..<150 {
        var numbers = SeededNumbers(state: UInt64(9000 + index))
        let rowCount = index % 13 == 0 ? 0 : index % 7 == 0 ? 10 : 8
        let spacing: CGFloat = index % 3 == 0 ? 2 : 0, scale: CGFloat = [1, 1.4, 2][numbers.next(3)]
        let heights = (0..<rowCount).map { _ in CGFloat([72, 72, 100, 118.5][numbers.next(4)]) }
        var days: [PersonalEventGrid.Day] = [], dayValues: [[String: Any]] = []
        for _ in 0..<(1 + numbers.next(3)) {
            let periods = Array((patterns[[0, 0, 0, 1, 2, 3][numbers.next(6)]] + [960..<1005, 1005..<1050]).prefix(rowCount))
            var lessons: [PersonalEventGrid.Lesson] = [], row = 0
            while row < rowCount {
                let last = min(rowCount - 1, row + numbers.next(3))
                if numbers.next(4) > 0 {
                    let start = periods[row], end = periods[last]
                    lessons.append(.init(rows: row...last, minutes: numbers.next(9) == 0 ? nil : start.flatMap { start in end.map { start.lowerBound..<$0.upperBound } }))
                }
                // Some lessons run beside others.
                row = numbers.next(6) == 0 ? row + 1 : last + 1
            }
            var ranges: [Range<Int>] = []
            for _ in 0..<numbers.next(7) {
                let known = lessons.compactMap(\.minutes)
                switch numbers.next(4) {
                case 0 where !known.isEmpty: ranges.append(known[numbers.next(known.count)])
                case 1 where !known.isEmpty:
                    let one = known[numbers.next(known.count)], two = known[numbers.next(known.count)]
                    ranges.append(min(one.lowerBound, two.lowerBound)..<max(one.upperBound, two.upperBound))
                case 2:
                    let start = numbers.next(1435); ranges.append(start..<min(1440, start + [0, 1, 5, 10, 25, 90][numbers.next(6)]))
                default:
                    let one = marks[numbers.next(marks.count)], two = marks[numbers.next(marks.count)]
                    ranges.append(min(one, two)..<max(one, two))
                }
            }
            let day = ranges.enumerated().map { number, range in
                PersonalEventDay.Item(event: event("e\(number)", "予定", .allDay(first: day, last: day)), minutes: numbers.next(20) == 0 ? nil : range)
            }
            days.append(.init(items: day, periods: periods, lessons: lessons))
            dayValues.append(["items": day.map { bounds($0.minutes) }, "periods": periods.map { bounds($0) },
                "lessons": lessons.map { [$0.rows.lowerBound, $0.rows.upperBound] as [Int] + bounds($0.minutes) }])
        }
        func boxes(_ value: [[PersonalEventGrid.Box]]) -> [[[Any]]] {
            value.map { $0.map { box in
                let style: [Any]
                switch box.style {
                case .filled(let lane, let lanes): style = ["filled", lane, lanes]
                case .frame(let index, let count): style = ["frame", index, count]
                case .outline(let index): style = ["outline", index, 0]
                }
                return [box.item.event.id, round6(box.y), round6(box.height)] + style
            } }
        }
        for style in PersonalEventExactStyle.allCases where style == .frame || index % 5 == 0 {
            let grid = PersonalEventGrid(days: days, rowHeights: heights, spacing: spacing, scale: scale, style: style)
            cases.append(["heights": heights.map(Double.init), "spacing": Double(spacing), "scale": Double(scale), "style": style.rawValue, "days": dayValues,
                "origins": grid.rowOrigins.map(round6), "height": round6(grid.height), "boxes": boxes(grid.days),
                "outlines": boxes(PersonalEventGrid.outlines(days: days, rowHeights: heights, spacing: spacing, scale: scale, style: style))])
        }
    }
    return ["day": day.iso8601, "events": dayInputs, "items": dayExpected, "lesson": lesson.map { [$0.lowerBound, $0.upperBound] as [Int] }, "grids": cases]
}
