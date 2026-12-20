library code_editor;

import 'package:flutter/material.dart';
import 'package:flutter_highlight/flutter_highlight.dart';
import 'package:font_awesome_flutter/font_awesome_flutter.dart';

import 'ToolButton.dart';
import 'formatters/html.dart';

part 'EditorModel.dart';
part 'FileEditor.dart';
part 'EditorModelStyleOptions.dart';
part 'Theme.dart';

class CodeEditor extends StatefulWidget {
  /// The EditorModel in order to control the editor.
  late final EditorModel model;

  /// Function to execute when the user saves changes in a file.
  /// This is a function that takes [language] and [value] as arguments.
  ///
  /// - [language] is the language of the file edited by the user.
  /// - [value] is the content of the file.
  final void Function(String language, String value)? onSubmit;

  /// You can disable the navigation bar like this:
  ///
  /// ```
  /// CodeEditor(
  ///   disableNavigationbar: true, // hides the navigation bar
  /// )
  /// ```
  ///
  /// By default, the value is `false`.
  ///
  /// WARNING: if you set the value to `true`, only the first
  /// file will be displayed in the editor because
  /// it's not possible to switch between other files without the navigation bar.
  final bool disableNavigationbar;

  /// The list of languages that the editor is allowed to auto-format on save.
  /// As of now, only "html" is supported:
  ///
  /// ```
  /// CodeEditor(
  ///   formatters: const ["html"]
  /// )
  /// ```
  ///
  /// IMPORTANT: this is an experimental feature,
  /// there could be some edge cases that the auto-formatter doesn't handle.
  /// If you have issues with it, please consider reporting an issue on the GitHub repo.
  final List<String> formatters;

  /// A function you can call right before the modification of a file is applied.
  ///
  /// ### Note that it is called before the auto-formatting.
  ///
  /// Be aware that if you apply changes to any file of a particular language,
  /// and at the same time allow the auto-formatting of this same language,
  /// considering it is supported by the editor and allowed by you,
  /// then the result of your function might not be the exact output the file will receive
  ///
  /// ```
  /// CodeEditor(
  ///   model: model,
  ///   textModifier: (String language, String content) {
  ///     if (language == "html") {
  ///       // the content of any HTML file will become the return value
  ///       // when they are modified
  ///       return myCustomHTMLFormatter(content);
  ///     } else {
  ///       return content;
  ///     }
  ///   },
  /// )
  /// ```
  final String Function(String language, String content)? textModifier;

  /// Creates a code editor that helps users to write and read code on mobile.
  ///
  /// You can define:
  /// - [model] an `EditorModel`, to control the editor, its content and its files (required, if you don't want it, use `CodeEditor.empty()`)
  /// - [onSubmit] a `Function(String language, String value)` executed when the user submits changes in a file.
  /// - [textModifier] a `String Function(String language, String content)` that allows you to change the modifications of the user before it is saved.
  /// - [disableNavigationbar] if set to true, the navigation bar will be hidden. By default, it is false.
  /// - [formatters] the list of languages the editor is allowed to auto-format on save. As of now, only `html` is supported.
  ///
  /// ```
  /// CodeEditor(
  ///   model: myModel,
  /// )
  /// ```
  CodeEditor({
    Key? key,
    required this.model,
    this.textModifier,
    this.onSubmit,
    this.disableNavigationbar = false,
    this.formatters = const [],
  }) : super(key: key);

  /// Creates a code editor that helps users to write and read code on mobile.
  ///
  /// - [onSubmit] a `Function(String language, String value)` executed when the user submits changes in a file.
  /// - [textModifier] a `String Function(String language, String content)` that allows you to change the modifications of the user before it is saved.
  /// - [disableNavigationbar] if set to `true`, the navigation bar will be hidden. By default, it is `false`.
  /// - [formatters] the list of languages the editor is allowed to auto-format on save. As of now, only `html` is supported.
  CodeEditor.empty({
    Key? key,
    this.textModifier,
    this.disableNavigationbar = false,
    this.onSubmit,
    this.formatters = const [],
  }) : super(key: key) {
    this.model = EditorModel();
  }

  @override
  _CodeEditorState createState() => _CodeEditorState();
}

class _CodeEditorState extends State<CodeEditor> {
  /// We need it to control the content of the text field.
  late TextEditingController editingController;

  int? lastSyncedPosition;
  String? lastSyncedCode;

  /// The text field wants a focus node.
  FocusNode focusNode = FocusNode();

  // For each file,
  // a stack of undos
  // and a stack of redos.
  // As the user does something in the application, we PUSH an action onto the undo stack.
  // If the user "undos" an action, we POP off the undo stack, do the operation, then we PUSH an action onto the redo stack
  // If the user undos multiple times, then does not redo but instead performs a unique action, we consider the redo stack lost
  Map<int, List<String>> undos = {};
  Map<int, List<String>> redos = {};

  @override
  void initState() {
    super.initState();

    final String initialCode =
        widget.model.getCodeWithIndex(widget.model.position) ?? "";
    editingController = TextEditingController(text: initialCode);
    lastSyncedPosition = widget.model.numberOfFiles == 0
        ? null
        : widget.model.position;
    lastSyncedCode = initialCode;
    widget.model.addListener(_modelChanged);
  }

  @override
  void dispose() {
    widget.model.removeListener(_modelChanged);
    editingController.dispose();
    focusNode.dispose();
    super.dispose();
  }

  @override
  void didUpdateWidget(covariant CodeEditor oldWidget) {
    super.didUpdateWidget(oldWidget);
    if (oldWidget.model != widget.model) {
      oldWidget.model.removeListener(_modelChanged);
      widget.model.addListener(_modelChanged);
      undos.clear();
      redos.clear();
      final int position = widget.model.position;
      final String code = widget.model.getCodeWithIndex(position) ?? "";
      editingController.text = code;
      lastSyncedPosition = widget.model.numberOfFiles == 0 ? null : position;
      lastSyncedCode = code;
    }
  }

  void _modelChanged() {
    if (!mounted) {
      return;
    }
    final int position = widget.model.position;
    final String code = widget.model.getCodeWithIndex(position) ?? "";
    if (position != lastSyncedPosition ||
        (!widget.model.isEditing && code != lastSyncedCode)) {
      editingController.text = code;
      lastSyncedPosition = position;
      lastSyncedCode = code;
    }
    setState(() {});
  }

  void recordBeforeAction(int index) {
    final FileEditor? file = widget.model.getFileWithIndex(index);
    if (file == null) {
      return;
    }
    undos.putIfAbsent(index, () => <String>[]).add(file.code);
    clearRedos(
      index,
    ); // if the user edits an older version, the redo stack is lost
  }

  void clearRedos(int index) {
    redos[index] = [];
  }

  void undo() {
    final int currentPosition = widget.model.position;
    final FileEditor? editedFile = widget.model.getFileWithIndex(
      currentPosition,
    );
    final List<String>? undoStack = undos[currentPosition];
    if (editedFile == null || undoStack == null || undoStack.isEmpty) {
      return;
    }
    final String previousState = undoStack.removeLast();
    final String currentState = editedFile.code;
    redos.putIfAbsent(currentPosition, () => <String>[]).add(currentState);
    setState(() {
      widget.model.updateCodeOfIndex(currentPosition, previousState);
      editingController.text = previousState;
      lastSyncedPosition = currentPosition;
      lastSyncedCode = previousState;
    });
  }

  void redo() {
    final int currentPosition = widget.model.position;
    final FileEditor? currentFile = widget.model.getFileWithIndex(
      currentPosition,
    );
    final List<String>? redoStack = redos[currentPosition];
    if (currentFile == null || redoStack == null || redoStack.isEmpty) {
      return;
    }
    final String nextState = redoStack.removeLast();
    undos.putIfAbsent(currentPosition, () => <String>[]).add(currentFile.code);
    setState(() {
      widget.model.updateCodeOfIndex(currentPosition, nextState);
      editingController.text = nextState;
      lastSyncedPosition = currentPosition;
      lastSyncedCode = nextState;
    });
  }

  /// Set the cursor at the end of the editableText.
  void placeCursorAtTheEnd() {
    editingController.selection = TextSelection.fromPosition(
      TextPosition(offset: editingController.text.length),
    );
  }

  /// Place the cursor where it's needed.
  ///
  /// - [pos] the index where to place the cursor in the text field
  void placeCursor(int pos) {
    final int clampedPos = pos.clamp(0, editingController.text.length);
    editingController.selection = TextSelection.fromPosition(
      TextPosition(offset: clampedPos),
    );
  }

  /// Modifies a file according to its language to follow a precise format.
  String format(String content, String language) {
    switch (language) {
      case "html":
        return formatHTML(content);
      default:
        return content;
    }
  }

  /// The Text widget corresponding to the name of a file in the navigation bar.
  Text showFilename(String name, bool isSelected) {
    return Text(
      name,
      style: TextStyle(
        fontFamily: "monospace",
        letterSpacing: 1.0,
        fontWeight: FontWeight.normal,
        fontSize: widget.model.styleOptions.fontSizeOfFilename,
        color: isSelected
            ? widget.model.styleOptions.editorFilenameColor
            : widget.model.styleOptions.editorFilenameColor.withOpacity(0.5),
      ),
    );
  }

  /// Build the navigation bar.
  Container buildNavbar() {
    return Container(
      width: double.infinity,
      height: 60,
      decoration: BoxDecoration(
        color: widget.model.styleOptions.editorColor,
        border: Border(
          bottom: BorderSide(
            color: widget.model.styleOptions.editorBorderColor,
          ),
        ),
      ),
      child: ListView.builder(
        padding: EdgeInsets.only(left: 15),
        itemCount: widget.model.numberOfFiles,
        scrollDirection: Axis.horizontal,
        itemBuilder: (context, int index) {
          final FileEditor? file = widget.model.getFileWithIndex(index);
          if (file == null) {
            return SizedBox.shrink();
          }

          return Container(
            margin: EdgeInsets.only(right: 15),
            child: Center(
              child: GestureDetector(
                // Checks if the position of the navbar is the current file.
                child: showFilename(file.name, widget.model.position == index),
                onTap: () {
                  if (widget.model.isEditing ||
                      index == widget.model.position) {
                    return;
                  }
                  widget.model.changeIndexTo(index);
                },
              ),
            ),
          );
        },
      ),
    );
  }

  /// Creates the text field.
  SingleChildScrollView buildEditableText() {
    return SingleChildScrollView(
      child: Container(
        padding: EdgeInsets.only(right: 10, left: 10, top: 10, bottom: 50),
        child: TextField(
          decoration: InputDecoration(border: InputBorder.none),
          autofocus: true,
          keyboardType: TextInputType.multiline,
          maxLines: null,
          style: widget.model.styleOptions.textStyleOfTextField,
          focusNode: focusNode,
          controller: editingController,
          onTapOutside: (_) {
            if (widget.model.styleOptions.removeFocusOfTextFieldOnTapOutside) {
              // Because it's too annoying on IPhone
              if (focusNode.hasFocus) {
                focusNode.unfocus();
              }
            }
          },
          toolbarOptions: widget.model.styleOptions.toolbarOptions,
        ),
      ),
    );
  }

  /// Creates the edit button and the save button ("OK") with a
  /// particular function to execute.
  ///
  /// This button won't appear if the current file is set as `readonly`.
  Widget editButton(String name, void Function() press) {
    final FileEditor? file = widget.model.getFileWithIndex(
      widget.model.position,
    );
    if (file == null || file.readonly) {
      return SizedBox.shrink();
    }
    final opt = widget.model.styleOptions;
    List<ElevatedButton> buttons = [];
    if (widget.model.styleOptions.showUndoRedoButtons) {
      ElevatedButton undoButton = ElevatedButton(
        style: ElevatedButton.styleFrom(
          elevation: 0.0,
          backgroundColor: Colors.white.withOpacity(0),
        ),
        child: FaIcon(
          FontAwesomeIcons.arrowRotateLeft,
          color: Colors.white.withOpacity(0.5),
          size: 18,
        ),
        onPressed: () {
          undo();
        },
      );
      ElevatedButton redoButton = ElevatedButton(
        style: ElevatedButton.styleFrom(
          elevation: 0.0,
          backgroundColor: Colors.white.withOpacity(0),
        ),
        child: FaIcon(
          FontAwesomeIcons.arrowRotateRight,
          color: Colors.white.withOpacity(0.5),
          size: 18,
        ),
        onPressed: () {
          redo();
        },
      );
      if (opt.reverseEditAndUndoRedoButtons) {
        // it will get reversed afterwards
        // so that it's always `undoButton` before `redoButton`
        buttons.addAll([redoButton, undoButton]);
      } else {
        buttons.addAll([undoButton, redoButton]);
      }
    }
    buttons.add(
      ElevatedButton(
        style: ElevatedButton.styleFrom(
          backgroundColor: opt.editButtonBackgroundColor,
        ),
        onPressed: press,
        child: Text(
          name,
          style: TextStyle(
            fontSize: 16.0,
            fontFamily: "monospace",
            fontWeight: FontWeight.normal,
            color: opt.editButtonTextColor,
          ),
        ),
      ),
    );
    // if the user allowed modifications:
    return Positioned(
      bottom: opt.editButtonPosBottom,
      right: opt.editButtonPosRight,
      top:
          (widget.model.isEditing &&
              opt.editButtonPosTop != null &&
              opt.editButtonPosTop! < 50)
          ? 50
          : opt.editButtonPosTop,
      left: opt.editButtonPosLeft,
      child: Row(
        children: opt.reverseEditAndUndoRedoButtons
            ? buttons.reversed.toList()
            : buttons,
      ),
    );
  }

  /// Add a particular string where the cursor is in the text field.
  /// - [str] the string to insert
  /// - [diff] by default, the cursor is placed after the placed string, but you can change this (example: -1 when quotes are placed in order to have the cursor at the center of the quotes)
  void insertIntoTextField(String str, {int diff = 0}) {
    final TextSelection selection = editingController.selection;
    final String baseText = editingController.text;
    int start;
    int end;
    if (selection.baseOffset < 0 || selection.extentOffset < 0) {
      start = baseText.length;
      end = baseText.length;
    } else {
      final int baseOffset = selection.baseOffset.clamp(0, baseText.length);
      final int extentOffset = selection.extentOffset.clamp(0, baseText.length);
      start = baseOffset < extentOffset ? baseOffset : extentOffset;
      end = baseOffset > extentOffset ? baseOffset : extentOffset;
    }
    final String newText = baseText.replaceRange(start, end, str);
    editingController.text = newText;
    final int cursorPos = (start + str.length + diff).clamp(0, newText.length);
    placeCursor(cursorPos);
  }

  @override
  Widget build(BuildContext context) {
    /// Gets the style options from the parent widget.
    final EditorModelStyleOptions opt = widget.model.styleOptions;

    /// Which file in the list of file?
    final int position = widget.model.position;

    /// The content of the file where position corresponds to the list of file.
    final String? code = widget.model.getCodeWithIndex(position);

    /// Creates the toolbar.
    Widget toolBar() {
      final List<ToolButton> toolButtons = [
        ToolButton(
          press: () => insertIntoTextField("\t"),
          icon: FontAwesomeIcons.indent,
        ),
        ToolButton(
          press: () => insertIntoTextField("<"),
          icon: FontAwesomeIcons.chevronLeft,
        ),
        ToolButton(
          press: () => insertIntoTextField(">"),
          icon: FontAwesomeIcons.chevronRight,
        ),
        ToolButton(
          press: () => insertIntoTextField('""', diff: -1),
          icon: FontAwesomeIcons.quoteLeft,
        ),
        ToolButton(press: () => insertIntoTextField(":"), symbol: ":"),
        ToolButton(press: () => insertIntoTextField(";"), symbol: ";"),
        ToolButton(
          press: () => insertIntoTextField('()', diff: -1),
          symbol: "()",
        ),
        ToolButton(
          press: () => insertIntoTextField('{}', diff: -1),
          symbol: "{}",
        ),
        ToolButton(
          press: () => insertIntoTextField('[]', diff: -1),
          symbol: "[]",
        ),
        ToolButton(
          press: () => insertIntoTextField("-"),
          icon: FontAwesomeIcons.minus,
        ),
        ToolButton(
          press: () => insertIntoTextField("="),
          icon: FontAwesomeIcons.equals,
        ),
        ToolButton(
          press: () => insertIntoTextField("+"),
          icon: FontAwesomeIcons.plus,
        ),
        ToolButton(
          press: () => insertIntoTextField("/"),
          icon: FontAwesomeIcons.divide,
        ),
        ToolButton(
          press: () => insertIntoTextField("*"),
          icon: FontAwesomeIcons.xmark,
        ),
      ];

      return Container(
        height: 50,
        width: double.infinity,
        decoration: BoxDecoration(
          color: opt.editorColor,
          border: Border(bottom: BorderSide(color: opt.editorBorderColor)),
        ),
        child: ListView.builder(
          padding: EdgeInsets.only(left: 15, top: 8, bottom: 8),
          itemCount: toolButtons.length,
          scrollDirection: Axis.horizontal,
          itemBuilder: (context, int index) {
            final ToolButton btn = toolButtons[index];

            return Container(
              width: 55,
              margin: EdgeInsets.only(right: 15), // == padding right above
              child: TextButton(
                style: TextButton.styleFrom(
                  backgroundColor: opt.editorToolButtonColor,
                ),
                onPressed: btn.press,
                child: btn.icon == null
                    ? Text(
                        btn.symbol ?? "",
                        style: TextStyle(
                          color: opt.editorToolButtonTextColor,
                          fontSize: 16,
                          fontWeight: FontWeight.bold,
                          fontFamily: "monospace",
                        ),
                      )
                    : FaIcon(
                        btn.icon,
                        color: opt.editorToolButtonTextColor,
                        size: 15,
                      ),
              ),
            );
          },
        ),
      );
    }

    if (widget.model.numberOfFiles == 0) {
      return Column(
        children: <Widget>[
          widget.disableNavigationbar ? SizedBox.shrink() : buildNavbar(),
          Container(
            width: double.infinity,
            height: opt.heightOfContainer,
            color: opt.editorColor,
            child: Center(
              child: Text(
                "No files",
                style: TextStyle(
                  color: opt.editorFilenameColor,
                  fontFamily: opt.fontFamily,
                  fontSize: opt.fontSize,
                ),
              ),
            ),
          ),
        ],
      );
    }

    /// We toggle the editor and the text field.
    Widget buildContentEditor() {
      return widget.model.isEditing
          ? Stack(
              children: <Widget>[
                Column(
                  children: <Widget>[
                    toolBar(),
                    // Container of the EditableText
                    Container(
                      width: double.infinity,
                      height: opt.heightOfContainer,
                      decoration: BoxDecoration(
                        color: Colors.white,
                        border: Border(
                          bottom: BorderSide(
                            color: opt.editorBorderColor.withOpacity(0.4),
                          ),
                        ),
                      ),
                      child: buildEditableText(),
                    ),
                  ],
                ),
                // The OK button
                editButton("OK", () {
                  final int savePosition = widget.model.position;
                  final FileEditor? file = widget.model.getFileWithIndex(
                    savePosition,
                  );
                  if (file == null) {
                    return;
                  }
                  final String language = file.language;
                  setState(() {
                    recordBeforeAction(savePosition);

                    String newCode = editingController.text;
                    if (widget.textModifier != null) {
                      newCode = widget.textModifier!(language, newCode);
                    }
                    if (widget.formatters.contains(language)) {
                      newCode = format(newCode, language);
                    }
                    editingController.text = newCode;
                    widget.model.updateCodeOfIndex(savePosition, newCode);
                    widget.model.toggleEditing();
                    widget.onSubmit?.call(language, newCode);
                  });
                }),
              ],
            )
          : Stack(
              children: <Widget>[
                Container(
                  width: double.infinity,
                  height: opt.heightOfContainer,
                  color: opt.editorColor,
                  child: SingleChildScrollView(
                    child: Padding(
                      padding: opt.padding,
                      child: Column(
                        crossAxisAlignment: CrossAxisAlignment.start,
                        children: <Widget>[
                          HighlightView(
                            code ?? "there is no code",
                            language: widget.model.currentLanguage,
                            theme: opt.theme,
                            tabSize: opt.tabSize,
                            textStyle: TextStyle(
                              fontFamily: opt.fontFamily,
                              letterSpacing: opt.letterSpacing,
                              fontSize: opt.fontSize,
                              height: opt.lineHeight,
                            ),
                          ),
                        ],
                      ),
                    ),
                  ),
                ),
                editButton(opt.editButtonName, () {
                  setState(() {
                    widget.model.toggleEditing();
                    if (widget.model.isEditing) {
                      final int currentPosition = widget.model.position;
                      final String currentCode =
                          widget.model.getCodeWithIndex(currentPosition) ?? "";
                      editingController.text = currentCode;
                      lastSyncedPosition = currentPosition;
                      lastSyncedCode = currentCode;
                      if (opt.placeCursorAtTheEndOnEdit) {
                        WidgetsBinding.instance.addPostFrameCallback((_) {
                          if (mounted) {
                            placeCursorAtTheEnd();
                          }
                        });
                      }
                    }
                  });
                }),
              ],
            );
    }

    return Column(
      children: <Widget>[
        widget.disableNavigationbar ? SizedBox.shrink() : buildNavbar(),
        buildContentEditor(),
      ],
    );
  }
}
