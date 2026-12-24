#!/usr/bin/env python3
"""Fictional repeating events with starts from independent libraries (python-dateutil, recurring-ical-events).

Not part of CI: run it with the libraries on PYTHONPATH only to change the fixture.
"""
from datetime import date, datetime, timedelta, timezone
import json
from pathlib import Path
import random

from dateutil.rrule import rrulestr
import icalendar
import recurring_ical_events

FIXTURE = Path(__file__).resolve().parents[1] / 'Takupoke.Core.Tests/fixtures/calendar-recurrence.json'
JAPAN = timezone(timedelta(hours=9))
pick = random.Random(5545)
DAYS = ['MO', 'TU', 'WE', 'TH', 'FR', 'SA', 'SU']


def some(values, most):
    return ','.join(str(value) for value in pick.sample(values, pick.randint(1, most)))


def rule():
    frequency = pick.choice(['DAILY', 'WEEKLY', 'WEEKLY', 'MONTHLY', 'MONTHLY', 'YEARLY', 'YEARLY'])
    parts = ['FREQ=' + frequency]
    if pick.random() < .5:
        parts.append(f'INTERVAL={pick.randint(2, 5)}')
    if pick.random() < .3:
        parts.append('WKST=' + pick.choice(['SU', 'MO', 'WE']))
    if pick.random() < .3:
        parts.append('BYMONTH=' + some(list(range(1, 13)), 4))
    kind = pick.random()
    if frequency == 'WEEKLY' or frequency == 'DAILY':
        if kind < .7:
            parts.append('BYDAY=' + some(DAYS, 4))
    elif kind < .3:
        parts.append('BYMONTHDAY=' + some([1, 2, 13, 15, 29, 30, 31, -1, -2, -31], 3))
        if pick.random() < .4:
            parts.append('BYDAY=' + some(DAYS, 3))
    elif kind < .7:
        most = 5 if frequency == 'MONTHLY' or any(part.startswith('BYMONTH=') for part in parts) else 53
        # python-dateutil intersects plain and numbered weekdays of one rule; RFC 5545 lists them side by side.
        numbers = [''] if pick.random() < .2 else [1, 2, 3, most, -1, -2] if most == 5 else [1, 10, 20, 53, -1]
        ordinals = [str(value) + day for day in DAYS for value in numbers]
        parts.append('BYDAY=' + some(ordinals, 3))
    elif kind < .8 and frequency == 'YEARLY':
        parts.append('BYYEARDAY=' + some([1, 60, 100, 366, -1, -366], 3))
    elif kind < .9 and frequency == 'YEARLY':
        parts.append('BYWEEKNO=' + some([1, 2, 20, 52, 53, -1], 3))
        parts.append('BYDAY=' + some(DAYS, 2))
    if any(part.startswith(('BYDAY', 'BYMONTHDAY')) for part in parts) and frequency != 'DAILY' and pick.random() < .3:
        parts.append('BYSETPOS=' + some([1, 2, -1, -2], 2))
    return ';'.join(parts)


rules = []
while len(rules) < 420:
    text = rule()
    start = datetime(2024, 1, 1, pick.randint(0, 23), pick.choice([0, 30])) + timedelta(days=pick.randint(0, 900))
    # The first start always belongs to the event, so it is chosen to follow the rule.
    first = rrulestr(text, dtstart=start).after(start, inc=True)
    # python-dateutil counts BYSETPOS from the start inside the first week, so such a start would not follow its own rule.
    if first is None or first.year > 2030 or rrulestr(text, dtstart=first).after(first, inc=True) != first:
        continue
    ending = pick.random()
    if ending < .25:
        text += f';COUNT={pick.randint(1, 60)}'
    elif ending < .5:
        text += ';UNTIL=' + (first + timedelta(days=pick.randint(0, 2000))).strftime('%Y%m%dT%H%M%S')
    window = first + timedelta(days=pick.choice([-10, 0, 40, 400, 1500, 4000]))
    end = window + timedelta(days=pick.choice([30, 200, 800]))
    window, end = (value.replace(hour=0, minute=0) for value in (window, end))
    starts = [value for value in rrulestr(text, dtstart=first).between(window, end, inc=True) if value < end]
    rules.append({'start': first.strftime('%Y%m%dT%H%M%S'), 'rule': text, 'from': window.date().isoformat(), 'to': end.date().isoformat(),
                  'starts': [value.strftime('%Y%m%dT%H%M') for value in starts]})

# Time zones, exceptions and moved events in one calendar.
CUSTOM = '''BEGIN:VTIMEZONE
TZID:Fictional Eastern
BEGIN:STANDARD
DTSTART:16010101T020000
TZOFFSETFROM:-0400
TZOFFSETTO:-0500
RRULE:FREQ=YEARLY;INTERVAL=1;BYDAY=1SU;BYMONTH=11
END:STANDARD
BEGIN:DAYLIGHT
DTSTART:16010101T020000
TZOFFSETFROM:-0500
TZOFFSETTO:-0400
RRULE:FREQ=YEARLY;INTERVAL=1;BYDAY=2SU;BYMONTH=3
END:DAYLIGHT
END:VTIMEZONE'''


def event(uid, *lines):
    return '\n'.join(['BEGIN:VEVENT', 'UID:' + uid, 'DTSTAMP:20320101T000000Z', 'SUMMARY:' + uid, *lines, 'END:VEVENT'])


events = [
    event('newyork', 'DTSTART;TZID=America/New_York:20320301T090000', 'DTEND;TZID=America/New_York:20320301T100000', 'RRULE:FREQ=DAILY;UNTIL=20320401T130000Z'),
    event('custom', 'DTSTART;TZID=Fictional Eastern:20321025T090000', 'DTEND;TZID=Fictional Eastern:20321025T093000', 'RRULE:FREQ=WEEKLY;BYDAY=MO,TH;COUNT=8'),
    event('london', 'DTSTART;TZID=Europe/London:20321029T233000', 'DTEND;TZID=Europe/London:20321030T010000', 'RRULE:FREQ=DAILY;COUNT=5', 'EXDATE;TZID=Europe/London:20321030T233000,20321101T233000'),
    event('utc', 'DTSTART:20320404T000000Z', 'DTEND:20320404T010000Z', 'RRULE:FREQ=WEEKLY;COUNT=6', 'EXDATE:20320411T000000Z'),
    event('utc', 'RECURRENCE-ID:20320418T000000Z', 'DTSTART:20320419T030000Z', 'DTEND:20320419T040000Z'),
    event('utc', 'RECURRENCE-ID:20320425T000000Z', 'DTSTART:20320425T000000Z', 'DTEND:20320425T010000Z', 'STATUS:CANCELLED'),
    event('tokyo', 'DTSTART;TZID=Asia/Tokyo:20320401T130000', 'DURATION:PT1H30M', 'RRULE:FREQ=MONTHLY;BYDAY=1TH;COUNT=4', 'RDATE;TZID=Asia/Tokyo:20320410T130000'),
    event('days', 'DTSTART;VALUE=DATE:20320502', 'DTEND;VALUE=DATE:20320505', 'RRULE:FREQ=WEEKLY;INTERVAL=2;COUNT=4', 'EXDATE;VALUE=DATE:20320516'),
    event('single', 'DTSTART;VALUE=DATE:20320606'),
    event('night', 'DTSTART;TZID=Asia/Tokyo:20320630T220000', 'DTEND;TZID=Asia/Tokyo:20320701T020000'),
]
text = '\n'.join(['BEGIN:VCALENDAR', 'VERSION:2.0', 'PRODID:-//fictional//', CUSTOM, *events, 'END:VCALENDAR']).replace('\n', '\r\n') + '\r\n'
found = []
for component in recurring_ical_events.of(icalendar.Calendar.from_ical(text)).between(datetime(2032, 1, 1, tzinfo=JAPAN), datetime(2033, 1, 1, tzinfo=JAPAN)):
    if component.get('STATUS') == 'CANCELLED':
        continue
    start, end = component.start, component.end
    if isinstance(start, datetime):
        found.append([str(component['UID']), start.astimezone(timezone.utc).strftime('%Y-%m-%dT%H:%MZ'), end.astimezone(timezone.utc).strftime('%Y-%m-%dT%H:%MZ')])
    else:
        found.append([str(component['UID']), start.isoformat(), (end - timedelta(days=1)).isoformat()])
FIXTURE.write_text('{"rules":[\n' + ',\n'.join(json.dumps(item) for item in rules) + '],\n"calendar":' + json.dumps(text) + ',\n"events":' + json.dumps(sorted(found)) + '}\n')
print(len(rules), 'rules,', len(found), 'events')
