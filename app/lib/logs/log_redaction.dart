// Sources and licenses are listed in THIRD_PARTY_NOTICES.md under dsh-go 日志脱敏.

import 'dart:math' as math;
import 'dart:typed_data';

final _ansi = RegExp(r'\x1B\[[0-9;?]*[ -/]*[@-~]');

/// Strips ANSI escape sequences (DSH and node colour their output).
String _stripAnsi(String line) => line.replaceAll(_ansi, '');

/// What a removed value becomes.
const redactionMark = '•••';

/// Longest line kept whole.
const maxLineLength = 2000;

/// The launch-token mask the native side applies to every engine log line
/// (`CrashClassifier.redact`): `token=•••`.
// Singular token names are credentials except explicit counts and pagination cursors.
const _tokenName =
    r'(?!(?:[A-Za-z0-9_.-]*[_.-])?'
    r'(?:(?:max|min|prompt|completion|input|output|next|prev|previous|continuation|page|cursor|total)[_-]?)+'
    r'token(?![A-Za-z0-9_.-]))[A-Za-z0-9_.-]*token';
final _launchToken = RegExp(
  '(?<![A-Za-z0-9_.-])($_tokenName)=[A-Za-z0-9._~%:+/=-]+',
  caseSensitive: false,
);

/// `Authorization: Bearer <credential>` (and `Basic`).
final _bearer = RegExp(
  r'\b(Bearer|Basic)\s+(?!•)[A-Za-z0-9._~+/=-]+',
  caseSensitive: false,
);
final _authorizationScheme = RegExp(
  r'^(?:Bearer|Basic)$',
  caseSensitive: false,
);
final _maskedAuthorization = RegExp(
  r'^(?:Bearer|Basic)\s+•••$',
  caseSensitive: false,
);

// ECMAScript whitespace, shared with the Kotlin scanner.
const _space =
    '\u0009\u000A\u000B\u000C\u000D\u0020\u00A0\u1680'
    '\u2000\u2001\u2002\u2003\u2004\u2005\u2006\u2007\u2008\u2009\u200A'
    '\u2028\u2029\u202F\u205F\u3000\uFEFF';
final _inlineSpace = _space.replaceAll('\r', '').replaceAll('\n', '');

final _assignment = RegExp(
  r'''(?<![A-Za-z0-9_])([A-Za-z0-9_.-]*(?:passw(?:or)?d|passphrase|secret|credential|cookie|authorization|api[_-]?key|apikey|access[_-]?key|private[_-]?key|token)[A-Za-z0-9_.-]*)("?[^\S\r\n]*[:=])''',
  caseSensitive: false,
);
// `name=` at the end of a word is base64 padding (`YWJj=`), not an empty next field.
final _nextAssignment = RegExp(
  r'''[A-Za-z0-9_.-]+"?[^\S\r\n]*(?:=(?![=\s]|$)|:(?=[^\S\r\n]))''',
);
final _secretName = RegExp(
  r'passw(?:or)?d|passphrase|secret|credential|cookie|authorization',
  caseSensitive: false,
);
// Explicit credential names do not use value length or numeric content as a proxy.
// Use the live log's token-name rule, including its count/cursor exclusions.
final _credentialKey = RegExp(
  r'^(?:(?:.*[_.-])?(?:api[_-]?key|access[_-]?key|private[_-]?key)|' +
      _tokenName +
      r')$',
  caseSensitive: false,
);
final _privateKeyBegin = RegExp(r'-----BEGIN [A-Z0-9 ]{0,40}PRIVATE KEY-----');
final _privateKeyEnd = RegExp(r'-----END [A-Z0-9 ]{0,40}PRIVATE KEY-----');

/// Known credential prefixes kept in front of the mark, so a reader still
/// sees which kind of key was there (`sk-•••`).
const _prefixes = [
  'github_pat_',
  'sk_live_',
  'sk_test_',
  'rk_live_',
  'rk_test_',
  'whsec_',
  'glpat-',
  'xoxa-',
  'xoxb-',
  'xoxp-',
  'xoxr-',
  'xoxs-',
  'ghp_',
  'gho_',
  'ghu_',
  'ghs_',
  'ghr_',
  'npm_',
  'hf_',
  'sk-',
  'AIza',
  'AKIA',
  'ASIA',
  'LTAI',
  'AKID',
];

/// [text] with every credential removed:
///
/// - colour escapes stripped;
/// - API-key-shaped strings (the official secret-mask formats: `sk-…`,
///   `AIza…`, `ghp_…`, JWTs, private-key blocks, passwords in URLs) replaced
///   whole, keeping only a known prefix (`sk-•••`) or a key block's
///   BEGIN / END lines;
/// - the launch token, as the engine log already masks it (`token=•••`);
/// - `Bearer …` / `Basic …` credentials and the values of secret-named
///   assignments.
///
/// Unlike the chat's display mask, nothing of a key's own characters stays.
/// Lines longer than [maxLineLength] are cut first (an inlined image in a
/// log line says nothing to a reader, and it keeps the scan short).
String redactDiagnostics(String text) {
  var out = _stripAnsi(text);
  if (out.length > maxLineLength) {
    out = out
        .split('\n')
        .map((line) {
          if (line.length <= maxLineLength) return line;
          var end = maxLineLength;
          final before = line.codeUnitAt(end - 1);
          final after = line.codeUnitAt(end);
          // Keep a supplementary character whole at the truncation boundary.
          if (before >= 0xd800 &&
              before <= 0xdbff &&
              after >= 0xdc00 &&
              after <= 0xdfff) {
            end--;
          }
          return '${line.substring(0, end)}…';
        })
        .join('\n');
  }
  final secrets = _findSecrets(out);
  if (secrets.isNotEmpty) {
    final buffer = StringBuffer();
    var at = 0;
    for (final secret in secrets) {
      buffer
        ..write(out.substring(at, secret.start))
        ..write(_maskSpan(out.substring(secret.start, secret.end)));
      at = secret.end;
    }
    buffer.write(out.substring(at));
    out = buffer.toString();
  }
  out = out.replaceAllMapped(_launchToken, (m) => '${m[1]}=$redactionMark');
  out = out.replaceAllMapped(_bearer, (m) => '${m[1]} $redactionMark');
  return _redactAssignments(out);
}

// Keep quoted values, including a value cut before its closing quote, in one mask.
String _redactAssignments(String text) {
  final out = StringBuffer();
  var copied = 0;
  var cursor = 0;
  while (true) {
    final match = _assignment.allMatches(text, cursor).firstOrNull;
    if (match == null) break;
    final name = match[1]!;
    final start = match.end;
    var at = start;
    while (at < text.length && _inlineSpace.contains(text[at])) {
      at++;
    }
    final cookieHeader =
        (name.toLowerCase() == 'cookie' ||
            name.toLowerCase() == 'set-cookie') &&
        match[2]!.endsWith(':') &&
        !match[2]!.startsWith('"');
    // An empty assignment must not eat the next field or cross a log line.
    if (!cookieHeader && at > start && _assignmentAt(text, at)) {
      cursor = at;
      continue;
    }
    final quote =
        !cookieHeader &&
            at < text.length &&
            (text[at] == "'" || text[at] == '"')
        ? text[at]
        : null;
    if (quote != null) at++;
    final valueStart = at;
    if (quote != null) {
      while (at < text.length &&
          text[at] != quote &&
          text[at] != '\r' &&
          text[at] != '\n') {
        if (text[at] == r'\') {
          if (at + 1 == text.length ||
              text[at + 1] == '\r' ||
              text[at + 1] == '\n') {
            at++;
            break;
          }
          at++;
        }
        at++;
      }
    } else if (cookieHeader) {
      while (at < text.length && text[at] != '\r' && text[at] != '\n') {
        at++;
      }
    } else {
      final jsonValue =
          match.start > 0 &&
          text[match.start - 1] == '"' &&
          match[2]!.startsWith('"') &&
          match[2]!.endsWith(':');
      while (at < text.length &&
          !_space.contains(text[at]) &&
          !"\"',;&".contains(text[at]) &&
          (!jsonValue || !'}]'.contains(text[at]))) {
        at++;
      }
      final markedEnd = _maskedEnd(text, valueStart);
      final queryToken =
          name.toLowerCase() == 'token' &&
          match.start > 0 &&
          '?&#'.contains(text[match.start - 1]);
      if (markedEnd > valueStart &&
          (_assignmentAt(text, markedEnd) ||
              (queryToken &&
                  markedEnd < at &&
                  (text[markedEnd] == '#' ||
                      (text[markedEnd] == ')' && markedEnd + 1 == at))))) {
        at = markedEnd;
      }
    }
    if (quote == null &&
        !cookieHeader &&
        match.start > 0 &&
        text[match.start - 1] == '(' &&
        at > valueStart &&
        text[at - 1] == ')') {
      at--;
    }
    final value = text.substring(valueStart, at);
    final secret = _secretName.hasMatch(name);
    final authorization = name.toLowerCase().endsWith('authorization');
    final alreadyMasked =
        value == redactionMark ||
        (!secret && _maskedEnd(value, 0) == value.length) ||
        (authorization &&
            (_maskedAuthorization.hasMatch(value) ||
                (quote == null && _authorizationScheme.hasMatch(value))));
    if (value.isNotEmpty &&
        !alreadyMasked &&
        (secret ||
            _credentialKey.hasMatch(name) ||
            (!name.toLowerCase().endsWith('token') &&
                value.length >= 8 &&
                value.codeUnits.any((unit) => unit < 0x30 || unit > 0x39)))) {
      out
        ..write(text.substring(copied, valueStart))
        ..write(redactionMark);
      copied = at;
      cursor = quote != null && at < text.length && text[at] == quote
          ? at + 1
          : at;
    } else {
      // A value left readable (a cursor that is a URL) can carry a credential of its own.
      cursor = valueStart;
    }
  }
  return (out..write(text.substring(copied))).toString();
}

// A generic URI scheme is a value, not an empty field followed by an assignment.
bool _assignmentAt(String text, int start) =>
    _nextAssignment.matchAsPrefix(text, start) != null ||
    _assignment.matchAsPrefix(text, start) != null;

int _maskedEnd(String text, int start) {
  if (text.startsWith(redactionMark, start)) {
    return start + redactionMark.length;
  }
  for (final prefix in _prefixes) {
    if (text.startsWith('$prefix$redactionMark', start)) {
      return start + prefix.length + redactionMark.length;
    }
  }
  return start;
}

/// Redacts the log together so private-key blocks retain their line context.
List<String> redactLines(Iterable<String> lines) {
  final source = lines.toList();
  if (source.isEmpty) return source;
  return redactDiagnostics(source.join('\n')).split('\n');
}

/// A JSON-shaped value with every string through [redactDiagnostics]; keys
/// and non-string values unchanged (`"hasApiKey": true` stays readable).
Object? redactJson(Object? value) => switch (value) {
  String() => redactDiagnostics(value),
  Map() => {for (final e in value.entries) '${e.key}': redactJson(e.value)},
  Iterable() => [for (final v in value) redactJson(v)],
  _ => value,
};

String _maskSpan(String secret) {
  if (secret.startsWith('-----BEGIN')) {
    final begin = _privateKeyBegin.firstMatch(secret)?[0];
    if (begin == null) return redactionMark;
    if (secret == begin) return begin;
    if (!secret.contains('\n')) return redactionMark;
    final end = _privateKeyEnd.firstMatch(secret)?[0];
    return '$begin\n$redactionMark${end == null ? '' : '\n$end'}';
  }
  for (final prefix in _prefixes) {
    if (secret.startsWith(prefix)) return '$prefix$redactionMark';
  }
  return redactionMark;
}

/// [text] 里所有可识别的凭据,按位置排列、互不重叠。
///
/// 范围同官方:`sk-…`(至少一个数字)、`AIza…`、`ghp_` `github_pat_`
/// `glpat-` `npm_` `hf_`、`AKIA` `ASIA` `LTAI` `AKID`、`xoxb-` `sk_live_`
/// `rk_test_` `whsec_`、JWT、`-----BEGIN … PRIVATE KEY-----` 块、
/// `scheme://user:password@host` 的密码。`password=…` 这类赋值没有公开格式,
/// 不遮。
///
/// 线性:字面量扫描找候选起点,格式检查只做有界比较和"一类字符的连续段",
/// 段尾、下一个数字、下一个 `END` 行按文本记忆,没有可回溯的部分。
List<({int start, int end})> _findSecrets(String text) {
  final spans = <({int start, int end})>[];
  final scanner = _Scanner(text);
  for (
    var span = scanner.match(0);
    span != null;
    span = scanner.match(span.end)
  ) {
    spans.add(span);
  }
  return spans;
}

// ---------------------------------------------------------------------------
// 格式表

// ASCII code unit classes, as bits.
const _key = 1; // [A-Za-z0-9_-]
const _alnum = 2; // [A-Za-z0-9]
const _word = 4; // \w
const _alnumDash = 8; // [A-Za-z0-9-]
const _upperAlnum = 16; // [A-Z0-9]
const _label = 32; // [A-Z0-9 ]
const _scheme = 64; // [a-z0-9+.-]
const _lower = 128; // [a-z]
const _user = 256; // [^\s/:@?#]
const _password = 512; // [^\s/@?#]

final Uint16List _classes = () {
  final classes = Uint16List(128);
  for (var c = 0; c < 128; c++) {
    final upper = c >= 0x41 && c <= 0x5A;
    final lower = c >= 0x61 && c <= 0x7A;
    final digit = c >= 0x30 && c <= 0x39;
    final alnum = upper || lower || digit;
    // `\s / @ ? #` end an address's user name and password; `:` ends the name.
    final authority =
        !((c >= 9 && c <= 13) ||
            c == 0x20 ||
            c == 0x2F ||
            c == 0x40 ||
            c == 0x3F ||
            c == 0x23);
    classes[c] =
        (alnum || c == 0x5F || c == 0x2D ? _key : 0) |
        (alnum ? _alnum : 0) |
        (alnum || c == 0x5F ? _word : 0) |
        (alnum || c == 0x2D ? _alnumDash : 0) |
        (upper || digit ? _upperAlnum : 0) |
        (upper || digit || c == 0x20 ? _label : 0) |
        (lower || digit || c == 0x2B || c == 0x2E || c == 0x2D ? _scheme : 0) |
        (lower ? _lower : 0) |
        (authority && c != 0x3A ? _user : 0) |
        (authority ? _password : 0);
  }
  return classes;
}();

enum _Kind {
  /// A private key block from its `-----BEGIN` line.
  keyBlock,

  /// The password of an address that carries credentials.
  address,

  /// A provider key or token after its fixed prefix.
  prefixed,
}

enum _Shape {
  /// The whole run, at least `min`.
  run,

  /// `min` to `max`, then `\b`.
  bounded,

  /// At least `min`, with a digit among the first 256.
  sk,

  /// Exactly `min`.
  google,

  /// Three runs joined by `.eyJ` and `.`.
  jwt,
}

class _Format {
  const _Format(this.literal, this.kind)
    : shape = _Shape.run,
      run = 0,
      min = 0,
      max = 0;

  const _Format.prefixed(
    this.literal,
    this.shape,
    this.run,
    this.min, [
    this.max = 0,
  ]) : kind = _Kind.prefixed;

  /// ASCII literal the candidate begins with; no literal occurs inside another.
  final String literal;
  final _Kind kind;
  final _Shape shape;

  /// Class bit of the run after the literal.
  final int run;
  final int min;
  final int max;
}

/// Every prefixed format matches more than the 8 characters a mask leaves
/// readable.
const _formats = <_Format>[
  _Format('-----BEGIN ', _Kind.keyBlock),
  _Format('://', _Kind.address),
  _Format.prefixed('sk-', _Shape.sk, _key, 20),
  _Format.prefixed('AIza', _Shape.google, _key, 35),
  _Format.prefixed('ghp_', _Shape.run, _alnum, 36),
  _Format.prefixed('gho_', _Shape.run, _alnum, 36),
  _Format.prefixed('ghu_', _Shape.run, _alnum, 36),
  _Format.prefixed('ghs_', _Shape.run, _alnum, 36),
  _Format.prefixed('ghr_', _Shape.run, _alnum, 36),
  _Format.prefixed('github_pat_', _Shape.run, _word, 22),
  _Format.prefixed('glpat-', _Shape.run, _key, 20),
  _Format.prefixed('npm_', _Shape.run, _alnum, 36),
  _Format.prefixed('hf_', _Shape.run, _alnum, 30),
  _Format.prefixed('AKIA', _Shape.bounded, _upperAlnum, 16, 16),
  _Format.prefixed('ASIA', _Shape.bounded, _upperAlnum, 16, 16),
  _Format.prefixed('LTAI', _Shape.bounded, _alnum, 12, 20),
  _Format.prefixed('AKID', _Shape.bounded, _alnum, 28, 36),
  _Format.prefixed('xoxa-', _Shape.run, _alnumDash, 10),
  _Format.prefixed('xoxb-', _Shape.run, _alnumDash, 10),
  _Format.prefixed('xoxp-', _Shape.run, _alnumDash, 10),
  _Format.prefixed('xoxr-', _Shape.run, _alnumDash, 10),
  _Format.prefixed('xoxs-', _Shape.run, _alnumDash, 10),
  _Format.prefixed('sk_live_', _Shape.run, _alnum, 16),
  _Format.prefixed('sk_test_', _Shape.run, _alnum, 16),
  _Format.prefixed('rk_live_', _Shape.run, _alnum, 16),
  _Format.prefixed('rk_test_', _Shape.run, _alnum, 16),
  _Format.prefixed('whsec_', _Shape.run, _alnum, 24),
  _Format.prefixed('eyJ', _Shape.jwt, _key, 8, 2048),
];

/// Formats by the first code unit of their literal.
final List<List<int>?> _byFirst = () {
  final table = List<List<int>?>.filled(128, null);
  for (var i = 0; i < _formats.length; i++) {
    (table[_formats[i].literal.codeUnitAt(0)] ??= []).add(i);
  }
  return table;
}();

/// Length of the longest proper suffix of each literal that begins a literal.
/// The scan resumes there, so a key block whose first dash ends `sk-` is
/// still seen.
final Uint8List _overlap = Uint8List.fromList([
  for (final format in _formats) _suffixOverlap(format.literal),
]);

int _suffixOverlap(String literal) {
  for (var size = literal.length - 1; size > 0; size--) {
    final suffix = literal.substring(literal.length - size);
    if (_formats.any((f) => f.literal.startsWith(suffix))) return size;
  }
  return 0;
}

/// Prefixed formats leave this many leading characters readable.

// Memo layout: four `[A-Za-z0-9_-]` run pairs replaced in turn, then one pair
// per other run class, the next digit, and the next key-block `END` line.
const _keySlots = 0;
const _keyNext = 8;
const _alnumSlot = 9;
const _wordSlot = 11;
const _alnumDashSlot = 13;
const _upperAlnumSlot = 15;
const _userSlot = 17;
const _passwordSlot = 19;
const _digitFrom = 21;
const _digitAt = 22;
const _blockFrom = 23;
const _blockEndStart = 24;
const _blockEnd = 25;

/// Start of the password that the last address check accepted.
const _candidateStart = 26;
const _memoSize = 27;

/// `\s` above ASCII.
bool _isWideSpace(int c) =>
    c == 0xA0 ||
    c == 0x1680 ||
    (c >= 0x2000 && c <= 0x200A) ||
    c == 0x2028 ||
    c == 0x2029 ||
    c == 0x202F ||
    c == 0x205F ||
    c == 0x3000 ||
    c == 0xFEFF;

/// One text's scanning state. Run ends, the next digit and the next key-block
/// `END` line are memoized, so each is measured once per text and the queries
/// of one pass cost, together, time linear in the text.
class _Scanner {
  _Scanner(this.text) : length = text.length;

  final String text;
  final int length;
  final Int32List _memo = Int32List(_memoSize)..fillRange(0, _memoSize, -1);

  /// Format of the literal [_nextLiteral] found last.
  int _found = 0;

  /// The nearest credential at or after [from]. Overlapping candidates of any
  /// format join the earliest one and take its mask, so no credential is drawn
  /// half masked. Candidates arrive in start order; an address password waits
  /// until the scan passes its start, and no other `://` can occur before
  /// then, because a user name and a password exclude `/`. A password that
  /// starts inside a range also ends inside it: the range holds the `:` before
  /// the password, so it is a key block, whose `END` line has spaces, or one
  /// that runs to the end of the text.
  ({int start, int end})? match(int from) {
    var start = -1;
    var end = -1;
    var deferredEnd = _addressBefore(from);
    var deferredStart = deferredEnd < 0 ? -1 : _memo[_candidateStart];
    var cursor = from;
    while (true) {
      if (end == length) break;
      final at = _nextLiteral(cursor);
      if (at < 0) break;
      final literal = _found;
      final format = _formats[literal];
      cursor = at + format.literal.length - _overlap[literal];
      if (deferredStart >= 0 && deferredStart <= at) {
        if (start < 0) {
          start = deferredStart;
          end = deferredEnd;
        } else if (deferredStart >= end) {
          break;
        }
        deferredStart = -1;
      }
      if (start >= 0 && at >= end) break;
      if (format.kind == _Kind.address) {
        deferredEnd = _addressPassword(at);
        deferredStart = deferredEnd < 0 ? -1 : _memo[_candidateStart];
        continue;
      }
      final candidateEnd = format.kind == _Kind.keyBlock
          ? _keyBlockEnd(at)
          : _prefixedEnd(format, at);
      if (candidateEnd < 0) continue;
      if (start < 0) {
        start = at;
        end = candidateEnd;
      } else if (candidateEnd > end) {
        end = candidateEnd;
      }
    }
    if (start < 0 && deferredStart >= 0) {
      start = deferredStart;
      end = deferredEnd;
    }
    if (start < 0) return null;
    return (start: start, end: end);
  }

  /// Offset of the first literal at or after [from], or -1; sets [_found].
  /// At most one literal starts at any offset.
  int _nextLiteral(int from) {
    for (var i = from; i < length; i++) {
      final c = text.codeUnitAt(i);
      if (c >= 128) continue;
      final candidates = _byFirst[c];
      if (candidates == null) continue;
      for (final candidate in candidates) {
        if (text.startsWith(_formats[candidate].literal, i)) {
          _found = candidate;
          return i;
        }
      }
    }
    return -1;
  }

  /// Code unit at [index]; -1 out of range.
  int _codeAt(int index) =>
      index >= 0 && index < length ? text.codeUnitAt(index) : -1;

  /// `\w` at [index]; out of range is not a word character.
  bool _isWordAt(int index) {
    final c = _codeAt(index);
    return c >= 0 && c < 128 && _classes[c] & _word != 0;
  }

  /// `[^\s/:@?#]` for one code unit.
  bool _isUserCode(int c) =>
      c < 128 ? _classes[c] & _user != 0 : !_isWideSpace(c);

  /// Offset after the run of [cls] characters at [start].
  int _runEnd(int cls, int start) {
    var i = start;
    if (cls == _user || cls == _password) {
      while (i < length) {
        final c = text.codeUnitAt(i);
        if (c < 128 ? _classes[c] & cls == 0 : _isWideSpace(c)) break;
        i++;
      }
    } else {
      while (i < length) {
        final c = text.codeUnitAt(i);
        if (c >= 128 || _classes[c] & cls == 0) break;
        i++;
      }
    }
    return i;
  }

  /// End of the `[A-Za-z0-9_-]` run at [start], through four memo pairs
  /// replaced in turn (a JWT measures three runs).
  int _keyRunEnd(int start) {
    for (var slot = _keySlots; slot < _keyNext; slot += 2) {
      if (_memo[slot] <= start && start <= _memo[slot + 1]) {
        return _memo[slot + 1];
      }
    }
    final end = _runEnd(_key, start);
    final next = (_memo[_keyNext] + 1) & 3;
    _memo[_keyNext] = next;
    _memo[_keySlots + 2 * next] = start;
    _memo[_keySlots + 2 * next + 1] = end;
    return end;
  }

  /// End of the run of [cls] at [start], through the memo pair at [slot].
  int _memoRunEnd(int cls, int slot, int start) {
    if (_memo[slot] <= start && start <= _memo[slot + 1]) {
      return _memo[slot + 1];
    }
    final end = _runEnd(cls, start);
    _memo[slot] = start;
    _memo[slot + 1] = end;
    return end;
  }

  int _classRunEnd(int cls, int start) => switch (cls) {
    _key => _keyRunEnd(start),
    _alnum => _memoRunEnd(cls, _alnumSlot, start),
    _word => _memoRunEnd(cls, _wordSlot, start),
    _alnumDash => _memoRunEnd(cls, _alnumDashSlot, start),
    _ => _memoRunEnd(cls, _upperAlnumSlot, start),
  };

  /// Offset of the first digit at or after [start], or the text length.
  int _nextDigit(int start) {
    if (_memo[_digitFrom] <= start && start <= _memo[_digitAt]) {
      return _memo[_digitAt];
    }
    var i = start;
    while (i < length) {
      final c = text.codeUnitAt(i);
      if (c >= 0x30 && c <= 0x39) break;
      i++;
    }
    _memo[_digitFrom] = start;
    _memo[_digitAt] = i;
    return i;
  }

  /// Offset after `[A-Z0-9 ]{0,40}PRIVATE KEY-----` at [start], or -1; reads
  /// at most 52 characters.
  int _labelEnd(int start) {
    final limit = math.min(length, start + 52);
    var i = start;
    while (i < limit) {
      final c = text.codeUnitAt(i);
      if (c >= 128 || _classes[c] & _label == 0) break;
      i++;
    }
    final tail = i - 11;
    return i < start + 52 &&
            tail >= start &&
            text.startsWith('PRIVATE KEY-----', tail)
        ? tail + 16
        : -1;
  }

  /// End of the `-----BEGIN [A-Z0-9 ]{0,40}PRIVATE KEY-----` block at [at]:
  /// after its first complete `END` line, or the end of the text; -1 for an
  /// invalid header.
  int _keyBlockEnd(int at) {
    final header = _labelEnd(at + 11);
    if (header < 0) return -1;
    if (_memo[_blockFrom] <= header && header <= _memo[_blockEndStart]) {
      return _memo[_blockEnd];
    }
    _memo[_blockFrom] = header;
    _memo[_blockEndStart] = length;
    _memo[_blockEnd] = length;
    for (
      var line = text.indexOf('-----END ', header);
      line >= 0;
      line = text.indexOf('-----END ', line + 1)
    ) {
      final end = _labelEnd(line + 9);
      if (end < 0) continue;
      _memo[_blockEndStart] = line;
      _memo[_blockEnd] = end;
      break;
    }
    return _memo[_blockEnd];
  }

  /// Whether `\b[a-z][a-z0-9+.-]{1,15}` ends at [at]; reads at most 16
  /// characters back.
  bool _schemeBefore(int at) {
    for (var start = at - 1; start >= 0 && start >= at - 16; start--) {
      final c = text.codeUnitAt(start);
      final bits = c < 128 ? _classes[c] : 0;
      if (bits & _scheme == 0) return false;
      if (bits & _lower != 0 && at - start >= 2 && !_isWordAt(start - 1)) {
        return true;
      }
    }
    return false;
  }

  /// The password in `\b[a-z][a-z0-9+.-]{1,15}://[^\s/:@?#]{0,256}:[^\s/@?#]+@`
  /// for the `://` at [at]; neither part crosses `?` or `#`, where the
  /// authority ends. Returns the password end with its start in the memo, or
  /// -1.
  int _addressPassword(int at) {
    if (!_schemeBefore(at)) return -1;
    final userStart = at + 3;
    final userEnd = _memoRunEnd(_user, _userSlot, userStart);
    if (userEnd - userStart > 256 || _codeAt(userEnd) != 0x3A) return -1;
    final start = userEnd + 1;
    final end = _memoRunEnd(_password, _passwordSlot, start);
    if (end == start || _codeAt(end) != 0x40) return -1;
    _memo[_candidateStart] = start;
    return end;
  }

  /// The address password at or after [from] whose `://` starts before
  /// [from], as [_addressPassword] returns it. The walk back over the user
  /// name runs only when a `:`, a password and `@` follow.
  int _addressBefore(int from) {
    if (from < 3) return -1;
    if (text.startsWith('://', from - 1)) return _addressPassword(from - 1);
    if (text.startsWith('://', from - 2)) return _addressPassword(from - 2);
    var index = from - 1;
    final before = text.codeUnitAt(index);
    int passwordStart;
    if (before == 0x3A) {
      passwordStart = from;
      index--;
    } else if (_isUserCode(before)) {
      final userEnd = _memoRunEnd(_user, _userSlot, from);
      if (_codeAt(userEnd) != 0x3A) return -1;
      passwordStart = userEnd + 1;
    } else {
      return text.startsWith('://', from - 3) ? _addressPassword(from - 3) : -1;
    }
    final passwordEnd = _memoRunEnd(_password, _passwordSlot, passwordStart);
    if (passwordEnd == passwordStart || _codeAt(passwordEnd) != 0x40) {
      return -1;
    }
    final lowest = math.max(0, passwordStart - 258);
    while (index >= lowest && _isUserCode(text.codeUnitAt(index))) {
      index--;
    }
    return index >= 2 && text.startsWith('://', index - 2)
        ? _addressPassword(index - 2)
        : -1;
  }

  /// End of the prefixed credential whose literal starts at [at], or -1.
  int _prefixedEnd(_Format format, int at) {
    if (_isWordAt(at - 1)) return -1;
    final start = at + format.literal.length;
    final min = format.min;
    if (format.shape == _Shape.sk) {
      final digit = _nextDigit(start);
      if (digit - start > 255) return -1;
      final end = _keyRunEnd(start);
      return end - start >= min && digit < end ? end : -1;
    }
    final end = _classRunEnd(format.run, start);
    final length = end - start;
    if (length < min) return -1;
    switch (format.shape) {
      case _Shape.run:
        return end;
      case _Shape.google:
        return start + min;
      case _Shape.bounded:
        return length <= format.max && !_isWordAt(end) ? end : -1;
      case _Shape.jwt:
        if (length > format.max || !text.startsWith('.eyJ', end)) return -1;
        final payloadStart = end + 4;
        final payloadEnd = _keyRunEnd(payloadStart);
        if (payloadEnd - payloadStart < min || _codeAt(payloadEnd) != 0x2E) {
          return -1;
        }
        final signatureEnd = _keyRunEnd(payloadEnd + 1);
        return signatureEnd - (payloadEnd + 1) >= min ? signatureEnd : -1;
      case _Shape.sk:
        return -1;
    }
  }
}
