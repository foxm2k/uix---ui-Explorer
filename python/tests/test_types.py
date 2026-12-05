"""Generated protocol types, methods and errors (AK-P2) – no daemon needed."""

from __future__ import annotations

import base64
import dataclasses
import inspect
import json
import pathlib
import re
import unittest

import uix
from uix import errors
from uix._generated import errors as generated_errors
from uix._generated import methods as generated_methods
from uix._generated import protocol

SCHEMA_DIR = pathlib.Path(__file__).resolve().parents[2] / "protocol" / "schema"


def snake(name: str) -> str:
    return re.sub(r"(?<=[a-z0-9])([A-Z])", r"_\1", name).lower()


class GeneratedTypesTests(unittest.TestCase):
    def test_wire_form_round_trips_with_snake_case_fields(self) -> None:
        wire = {
            "elementId": "e:7",
            "tech": "uia",
            "role": "button",
            "name": "OK",
            "class": "Button",
            "pid": 42,
            "rect": {"x": 1, "y": 2, "width": 30, "height": 40},
            "isOffscreen": False,
        }
        node = uix.NodeSummary.from_dict(wire)
        self.assertEqual(node.element_id, "e:7")
        self.assertEqual(node.class_, "Button")
        self.assertEqual(node.rect, uix.Rect(x=1, y=2, width=30, height=40))
        self.assertIsNone(node.aid)
        self.assertEqual(node.to_dict(), wire)  # optional None fields are left out

    def test_unknown_fields_are_ignored(self) -> None:
        node = uix.Rect.from_dict({"x": 0, "y": 0, "width": 1, "height": 1, "depth": 3})
        self.assertEqual(node.to_dict(), {"x": 0, "y": 0, "width": 1, "height": 1})

    def test_unknown_enum_values_stay_strings(self) -> None:
        attribute = uix.ModelAttribute.from_dict(
            {"key": "name", "op": "phonetic", "value": "x", "included": True, "caseInsensitive": False}
        )
        self.assertEqual(attribute.op, "phonetic")
        self.assertNotIsInstance(attribute.op, uix.FilterOp)
        self.assertEqual(attribute.to_dict()["op"], "phonetic")
        known = uix.ModelAttribute.from_dict(
            {"key": "name", "op": "fuzzy", "value": "x", "included": True, "caseInsensitive": False, "threshold": 1}
        )
        self.assertIs(known.op, uix.FilterOp.FUZZY)
        self.assertIsInstance(known.threshold, float)  # JSON 1 arrives as int
        self.assertEqual(json.dumps(known.to_dict()["op"]), '"fuzzy"')

    def test_nested_and_optional_lists(self) -> None:
        wire = {
            "segments": [
                {
                    "elementId": "e:2",
                    "included": True,
                    "tech": "uia",
                    "role": "edit",
                    "attributes": [],
                    "anchors": [{"relation": "rightOf", "selector": 'text[name="Name:"]', "included": True}],
                }
            ]
        }
        model = uix.SelectorModel.from_dict(wire)
        segment = model.segments[0]
        self.assertIsInstance(model.segments, tuple)
        self.assertIsNone(segment.nth)
        self.assertIsNotNone(segment.anchors)
        assert segment.anchors is not None
        self.assertIs(segment.anchors[0].relation, uix.SpatialRelation.RIGHT_OF)
        self.assertEqual(model.to_dict(), wire)

    def test_dataclasses_are_frozen_and_keyword_only(self) -> None:
        rect = uix.Rect(x=1, y=2, width=3, height=4)
        with self.assertRaises(dataclasses.FrozenInstanceError):
            rect.x = 5  # type: ignore[misc]
        with self.assertRaises(TypeError):
            uix.Rect(1, 2, 3, 4)  # type: ignore[misc]
        self.assertFalse(hasattr(rect, "__dict__"))  # slots

    def test_png_bytes_decodes_the_data(self) -> None:
        png = b"\x89PNG\r\n\x1a\nrest"
        result = uix.ElementScreenshotResult(
            mime_type="image/png",
            data=base64.b64encode(png).decode(),
            width=1,
            height=1,
            rect=uix.Rect(x=0, y=0, width=1, height=1),
            scale=1.0,
        )
        self.assertEqual(result.png_bytes(), png)

    def test_legend_lines_escape_names_like_the_cli(self) -> None:
        rect = uix.Rect(x=0, y=0, width=1, height=1)
        mark = uix.ScreenshotMark(
            label=42, element_id="e:42", tech="uia", role="button", name="Speichern", rect=rect, image_rect=rect
        )
        self.assertEqual(mark.legend_line(), '42 → e:42 button "Speichern"')
        forged = uix.ScreenshotMark(
            label=7, element_id="e:7", tech="cdp", role="a", name='x"\n\u20281 → e:1 button', rect=rect, image_rect=rect
        )
        self.assertEqual(forged.legend_line(), r'7 → e:7 cdp:a "x\"\n\u20281 → e:1 button"')
        self.assertNotIn("\n", forged.legend_line())
        unnamed = uix.ScreenshotMark(label=3, element_id="e:3", tech="uia", role="edit", rect=rect, image_rect=rect)
        result = uix.AnnotatedScreenshotResult(
            mime_type="image/png",
            data="",
            width=1,
            height=1,
            rect=rect,
            scale=1.0,
            marks=(mark, unnamed),
            truncated=True,
        )
        self.assertEqual(result.legend().split("\n")[:2], ['42 → e:42 button "Speichern"', "3 → e:3 edit"])
        self.assertTrue(result.legend().endswith("raise max_marks or take a screenshot of a smaller element"))
        empty = uix.AnnotatedScreenshotResult(
            mime_type="image/png", data="", width=1, height=1, rect=rect, scale=1.0, marks=(), truncated=False
        )
        self.assertEqual(empty.legend(), "(no visible interactive elements to mark)")

    def test_legend_roles_are_tokens_and_hidden_name_characters_escaped_like_the_cli(self) -> None:
        # Same inputs as the C# test Roles_and_techs_are_tokens_and_hidden_characters_in_names_are_escaped.
        rect = uix.Rect(x=0, y=0, width=1, height=1)
        role = "a" + chr(0x2028) + chr(0xA0) + "3" + chr(0xA0) + "→" + chr(0x85) + 'e:7"'
        name = "R" + chr(0x202E) + "Z" + chr(0x200B) + "😀"
        hostile = uix.ScreenshotMark(
            label=9, element_id="e:9", tech="x y", role=role, name=name, rect=rect, image_rect=rect
        )
        backslash = chr(92)
        expected = f'9 → e:9 x_y:a__3_→_e:7_ "R{backslash}u202eZ{backslash}u200b😀"'
        self.assertEqual(hostile.legend_line(), expected)
        self.assertEqual(len(hostile.legend_line().splitlines()), 1)
        empty_role = uix.ScreenshotMark(label=4, element_id="e:4", tech="uia", role="", rect=rect, image_rect=rect)
        self.assertEqual(empty_role.legend_line(), "4 → e:4 _")

    def test_every_schema_type_and_field_is_generated(self) -> None:
        schema = json.loads((SCHEMA_DIR / "protocol.schema.json").read_text(encoding="utf-8"))
        for name, definition in schema["$defs"].items():
            generated = getattr(protocol, name)
            if "enum" in definition:
                self.assertEqual([m.value for m in generated], definition["enum"], name)
                continue
            fields = {f.name: f for f in dataclasses.fields(generated)}
            properties = definition.get("properties", {})
            expected = {snake(p) + ("_" if snake(p) in ("class",) else "") for p in properties}
            self.assertEqual(set(fields), expected, name)
            for wire_name in properties:
                field = fields[snake(wire_name) + ("_" if wire_name == "class" else "")]
                optional = wire_name not in definition.get("required", [])
                self.assertEqual(field.default is None, optional, f"{name}.{wire_name}")

    def test_every_method_has_a_typed_wrapper(self) -> None:
        listing = json.loads((SCHEMA_DIR / "methods.json").read_text(encoding="utf-8"))
        self.assertEqual(uix.PROTOCOL_VERSION, listing["protocolVersion"])
        self.assertEqual(list(generated_methods.METHODS), [m["name"] for m in listing["methods"]])
        self.assertEqual(list(generated_methods.NOTIFICATIONS), [n["name"] for n in listing["notifications"]])
        for method in listing["methods"]:
            wrapper = getattr(uix.Client, snake(method["name"].replace(".", "_")))
            signature = inspect.signature(wrapper)
            self.assertIn("timeout", signature.parameters)
            self.assertIn("cancel", signature.parameters)
            self.assertEqual(signature.return_annotation, method["result"])
        signature = inspect.signature(uix.Client.selector_validate)
        self.assertEqual(signature.parameters["text"].kind, inspect.Parameter.POSITIONAL_OR_KEYWORD)
        self.assertEqual(signature.parameters["max_results"].kind, inspect.Parameter.KEYWORD_ONLY)

    def test_generated_files_carry_the_schema_hash(self) -> None:
        import hashlib

        types_text = (SCHEMA_DIR / "protocol.schema.json").read_text(encoding="utf-8").replace("\r\n", "\n")
        methods_text = (SCHEMA_DIR / "methods.json").read_text(encoding="utf-8").replace("\r\n", "\n")
        expected = hashlib.sha256((types_text + methods_text).encode("utf-8")).hexdigest()
        for module in (protocol, generated_methods, generated_errors):
            source = pathlib.Path(inspect.getfile(module)).read_text(encoding="utf-8")
            self.assertIn(f"# schema-sha256: {expected}\n", source)


class ErrorTests(unittest.TestCase):
    def test_every_error_code_has_its_class(self) -> None:
        listing = json.loads((SCHEMA_DIR / "methods.json").read_text(encoding="utf-8"))
        self.assertEqual(uix.ERROR_CODES, listing["errorCodes"])
        for name, code in listing["errorCodes"].items():
            error = errors.error_from_response({"code": code, "message": "m"})
            self.assertEqual(type(error).code, code)
            self.assertEqual(error.code_name, name)
            self.assertIsInstance(error, uix.UixError)
        expected = {
            -32602: uix.InvalidParamsError,
            -32001: uix.SelectorSyntaxError,
            -32002: uix.ElementStaleError,
            -32003: uix.UixTimeoutError,
            -32004: uix.AccessDeniedError,
            -32005: uix.PickerBusyError,
            -32006: uix.NotFoundError,
            -32007: uix.UnsupportedTechError,
            -32008: uix.NotCapturableError,
        }
        for code, cls in expected.items():
            self.assertIs(type(errors.error_from_response({"code": code, "message": "m"})), cls)

    def test_timeout_error_does_not_shadow_the_builtin(self) -> None:
        self.assertFalse(issubclass(uix.UixTimeoutError, TimeoutError))
        self.assertFalse(hasattr(uix, "TimeoutError"))
        self.assertTrue(issubclass(uix.WaitTimeoutError, uix.UixTimeoutError))
        error = errors.error_from_response({"code": -32003, "message": "slow"})
        self.assertFalse(error.client_side)  # type: ignore[attr-defined]
        self.assertEqual(str(error), "Timeout: slow")

    def test_selector_syntax_error_has_its_position(self) -> None:
        error = errors.error_from_response(
            {"code": -32001, "message": "Expected ']'.", "data": {"start": 7, "end": 8, "expected": ["]", ","]}}
        )
        assert isinstance(error, uix.SelectorSyntaxError)
        self.assertEqual((error.start, error.end, error.expected), (7, 8, ("]", ",")))
        self.assertEqual(str(error), "SelectorSyntax: Expected ']'. (at 7-8); expected: ], ,")
        bare = uix.SelectorSyntaxError("broken")
        self.assertEqual((bare.start, bare.end, bare.expected), (None, None, ()))

    def test_unknown_codes_and_cancellation(self) -> None:
        unknown = errors.error_from_response({"code": -31000, "message": "new", "data": {"x": 1}})
        self.assertIs(type(unknown), uix.UixError)
        self.assertEqual((unknown.code, unknown.data), (-31000, {"x": 1}))
        cancelled = errors.error_from_response({"code": -32800, "message": "Request canceled"})
        self.assertIsInstance(cancelled, uix.RequestCancelledError)
        self.assertIsInstance(errors.error_from_response("nonsense"), uix.UixError)


if __name__ == "__main__":
    unittest.main()
