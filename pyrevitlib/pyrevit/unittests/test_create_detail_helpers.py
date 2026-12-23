# -*- coding: utf-8 -*-
"""Revit-hosted tests for the detail, text and worksharing helpers of #4506.

Every test rolls back its changes.
"""

import unittest

from pyrevit import DB, PyRevitException, revit
from pyrevit.framework import to_clr_list
from pyrevit.revit.db import create, query

TEST_LEVEL = "Integration"
TEST_ENVIRONMENT = "Revit"
TOLERANCE = 1e-6
GROUP_NAME = "pyRevit 4506 test symbol"


class RollBackOnError(DB.IFailuresPreprocessor):
    """Rolls a commit back on an error instead of opening a modal dialog."""

    __namespace__ = "pyrevit.unittests.test_create_detail_helpers"

    def PreprocessFailures(self, accessor):
        """Roll back when a failure is more than a warning."""
        severity = accessor.GetSeverity()
        if severity == DB.FailureSeverity.Error:
            return DB.FailureProcessingResult.ProceedWithRollBack
        return DB.FailureProcessingResult.Continue


class RolledBackTestCase(unittest.TestCase):
    """Runs each test in a transaction group that is rolled back."""

    def setUp(self):
        """Skip family documents and open a transaction with two drafting views."""
        if revit.doc.IsFamilyDocument:
            self.skipTest("Requires model document, not family document")
        self.group = DB.TransactionGroup(revit.doc, "create detail helpers test")
        self.group.Start()
        self.transaction = DB.Transaction(revit.doc, "create detail helpers test")
        self.transaction.Start()
        options = self.transaction.GetFailureHandlingOptions()
        options.SetFailuresPreprocessor(RollBackOnError())
        options.SetClearAfterRollback(True)
        self.transaction.SetFailureHandlingOptions(options)
        self.source_view = self._drafting_view()
        self.target_view = self._drafting_view()
        self.text_type_id = revit.doc.GetDefaultElementTypeId(
            DB.ElementTypeGroup.TextNoteType
        )

    def tearDown(self):
        """Roll back the transaction group."""
        if self.transaction.HasStarted() and not self.transaction.HasEnded():
            self.transaction.RollBack()
        self.group.RollBack()

    def _drafting_view(self):
        view_type = next(
            x
            for x in DB.FilteredElementCollector(revit.doc).OfClass(DB.ViewFamilyType)
            if x.ViewFamily == DB.ViewFamily.Drafting
        )
        return DB.ViewDrafting.Create(revit.doc, view_type.Id)

    def _section_view(self):
        view_type = next(
            x
            for x in DB.FilteredElementCollector(revit.doc).OfClass(DB.ViewFamilyType)
            if x.ViewFamily == DB.ViewFamily.Section
        )
        frame = DB.Transform.Identity
        frame.Origin = DB.XYZ(10, 20, 10)
        frame.BasisX = DB.XYZ.BasisY
        frame.BasisY = DB.XYZ.BasisZ
        frame.BasisZ = DB.XYZ.BasisX
        box = DB.BoundingBoxXYZ()
        box.Transform = frame
        box.Min = DB.XYZ(-20, -20, 0)
        box.Max = DB.XYZ(20, 20, 10)
        return DB.ViewSection.CreateSection(revit.doc, view_type.Id, box)

    def _in_view(self, view, point):
        return (
            round(point.DotProduct(view.RightDirection), 6),
            round(point.DotProduct(view.UpDirection), 6),
        )

    def _symbol_type(self):
        """Group freshly restyled lines, which needs a regenerated document."""
        lines = [
            revit.doc.Create.NewDetailCurve(
                self.source_view, DB.Line.CreateBound(DB.XYZ(*start), DB.XYZ(*end))
            )
            for start, end in (((0, 0, 0), (2, 0, 0)), ((0, 0, 0), (0, 1, 0)))
        ]
        style_id = next(
            x for x in lines[0].GetLineStyleIds() if x != lines[0].LineStyle.Id
        )
        for line in lines:
            line.LineStyle = revit.doc.GetElement(style_id)
        return create.create_detail_group_type([x.Id for x in lines], GROUP_NAME)

    def _master(self, group_type):
        return next(iter(group_type.Groups))

    def _commit(self):
        self.assertEqual(self.transaction.Commit(), DB.TransactionStatus.Committed)

    def assertPoint(self, actual, expected):
        """Assert that two points match within tolerance."""
        self.assertLess(
            actual.DistanceTo(expected),
            TOLERANCE,
            "{} != {}".format(actual, expected),
        )


class CreateTextNoteTests(RolledBackTestCase):
    """Text notes anchored at their top-left corner."""

    def test_note_is_left_aligned_at_the_point(self):
        """The point is the note's anchor and lengths may be strings."""
        note = create.create_text_note(
            self.target_view, 3, "2'", "swatch", self.text_type_id
        )
        self.assertEqual(note.HorizontalAlignment, DB.HorizontalTextAlignment.Left)
        self.assertPoint(note.Coord, DB.XYZ(3, 2, 0))

    def test_other_alignment_is_applied(self):
        """A requested alignment replaces the default."""
        note = create.create_text_note(
            self.target_view,
            0,
            0,
            "title",
            self.text_type_id,
            horizontal_align=DB.HorizontalTextAlignment.Center,
        )
        self.assertEqual(note.HorizontalAlignment, DB.HorizontalTextAlignment.Center)

    def test_note_in_a_section_uses_view_directions(self):
        """The note is placed along the view's right and up directions."""
        view = self._section_view()
        note = create.create_text_note(view, 3, 2, "section", self.text_type_id)
        self.assertEqual(self._in_view(view, note.Coord), (3, 2))

    def test_empty_text_is_refused(self):
        """Revit creates no note for an empty string."""
        with self.assertRaises(PyRevitException) as caught:
            create.create_text_note(self.target_view, 0, 0, "", self.text_type_id)
        self.assertIn("empty", str(caught.exception))


class CreateSwatchRegionTests(RolledBackTestCase):
    """Rectangular swatches."""

    def test_region_covers_the_rectangle(self):
        """The region spans the given corner, width and height."""
        region = create.create_swatch_region(self.target_view, 1, 2, 3, "4'")
        self._commit()
        box = region.get_BoundingBox(self.target_view)
        self.assertPoint(DB.XYZ(box.Min.X, box.Min.Y, 0), DB.XYZ(1, 2, 0))
        self.assertPoint(DB.XYZ(box.Max.X, box.Max.Y, 0), DB.XYZ(4, 6, 0))

    def test_region_in_a_section_uses_view_directions(self):
        """A section takes a swatch in its own plane."""
        view = self._section_view()
        region = create.create_swatch_region(view, 1, 2, 3, 4)
        self._commit()
        corners = [
            self._in_view(view, curve.GetEndPoint(0))
            for loop in region.GetBoundaries()
            for curve in loop
        ]
        self.assertEqual(sorted(corners), [(1, 2), (1, 6), (4, 2), (4, 6)])


class DetailGroupTests(RolledBackTestCase):
    """Detail group types and their placed copies."""

    def test_copy_lands_in_the_target_view_and_commits(self):
        """A second instance of a new type commits."""
        group_type = self._symbol_type()
        master = self._master(group_type)
        copy = create.place_detail_group(master, self.target_view, (10, 5))
        self._commit()
        self.assertEqual(query.get_name(group_type), GROUP_NAME)
        self.assertEqual(copy.GroupType.Id, group_type.Id)
        self.assertEqual(copy.OwnerViewId, self.target_view.Id)
        self.assertEqual(master.OwnerViewId, self.source_view.Id)
        self.assertPoint(copy.Location.Point, DB.XYZ(10, 5, 0))

    def test_copy_into_the_master_view(self):
        """The master's own view is a valid target."""
        master = self._master(self._symbol_type())
        origin = master.Location.Point
        copy = create.place_detail_group(master, self.source_view, (10, 5))
        self._commit()
        self.assertEqual(copy.OwnerViewId, self.source_view.Id)
        self.assertPoint(copy.Location.Point, DB.XYZ(10, 5, 0))
        self.assertPoint(master.Location.Point, origin)

    def _offsets(self, group):
        origin = group.Location.Point
        points = []
        for member_id in group.GetMemberIds():
            curve = revit.doc.GetElement(member_id).GeometryCurve
            points.extend(curve.GetEndPoint(index) - origin for index in (0, 1))
        return points

    def _rounded(self, pairs):
        return sorted((round(x, 6), round(y, 6)) for x, y in pairs)

    def test_mirror_then_rotate_about_the_point(self):
        """The copy is mirrored left to right, then turned counter-clockwise."""
        master = self._master(self._symbol_type())
        expected = self._rounded((-p.Y, -p.X) for p in self._offsets(master))
        copy = create.place_detail_group(
            master, self.target_view, (10, 5), angle=90, mirror=True
        )
        self._commit()
        actual = self._rounded((p.X, p.Y) for p in self._offsets(copy))
        self.assertEqual(actual, expected)
        self.assertPoint(copy.Location.Point, DB.XYZ(10, 5, 0))

    def test_taken_name_is_refused(self):
        """A second type with the same name is not created."""
        self._symbol_type()
        line = revit.doc.Create.NewDetailCurve(
            self.source_view,
            DB.Line.CreateBound(DB.XYZ(0, 3, 0), DB.XYZ(1, 3, 0)),
        )
        with self.assertRaises(PyRevitException) as caught:
            create.create_detail_group_type([line.Id], GROUP_NAME)
        self.assertIn("already exists", str(caught.exception))

    def test_model_elements_are_refused(self):
        """A model line would make a model group."""
        plane = DB.SketchPlane.Create(
            revit.doc,
            DB.Plane.CreateByNormalAndOrigin(DB.XYZ.BasisZ, DB.XYZ.Zero),
        )
        line = revit.doc.Create.NewModelCurve(
            DB.Line.CreateBound(DB.XYZ.Zero, DB.XYZ(1, 0, 0)), plane
        )
        with self.assertRaises(PyRevitException) as caught:
            create.create_detail_group_type([line.Id], GROUP_NAME)
        self.assertIn("view-specific", str(caught.exception))


class WorksharingQueryTests(unittest.TestCase):
    """Worksharing checks on a model that is not workshared."""

    def setUp(self):
        """Skip workshared documents."""
        if revit.doc.IsWorkshared:
            self.skipTest("Requires a model that is not workshared")

    def test_not_workshared_model_has_no_central(self):
        """A model without worksharing is not attached to a central."""
        self.assertFalse(query.is_workshared_with_central())

    def test_not_workshared_model_has_no_checkout_status(self):
        """Elements of a model without worksharing have no status."""
        element = DB.FilteredElementCollector(revit.doc).OfClass(DB.View).FirstElement()
        self.assertIsNone(query.get_checkout_status(element))
        self.assertIsNone(query.get_checkout_status(element.Id))


if __name__ == "__main__":
    unittest.main()
