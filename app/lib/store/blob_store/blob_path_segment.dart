const Set<String> _reservedBlobPathSegmentNames = {
  'CON',
  'PRN',
  'AUX',
  'CLOCK\$',
  'NUL',
};

final RegExp _numberedReservedBlobPathSegmentName = RegExp(
  r'^(COM[0-9]|LPT[0-9])$',
);

/// 单个 Blob 路径段是否合法，规则见
/// `docs/openspec/changes/storage-architecture/design.md`「BlobStore」。
///
/// 段内冒号在 Windows 会写成 NTFS 备用数据流；保留设备名与尾部点/空格
/// 会被系统剥离或别名到设备，一并拒绝。空串语义由各调用方决定。
bool isValidBlobPathSegment(String segment) {
  if (segment.isEmpty ||
      segment == '.' ||
      segment == '..' ||
      segment.contains(r'\') ||
      segment.contains(':') ||
      segment.endsWith('.') ||
      segment.endsWith(' ')) {
    return false;
  }
  final baseName = segment.split('.').first.toUpperCase();
  return !_reservedBlobPathSegmentNames.contains(baseName) &&
      !_numberedReservedBlobPathSegmentName.hasMatch(baseName);
}
