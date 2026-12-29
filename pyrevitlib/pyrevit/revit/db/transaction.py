"""Revit transactions facility."""

from pyrevit import HOST_APP, DOCS, DB
from pyrevit import coreutils
from pyrevit.coreutils.logger import get_logger
from pyrevit.revit.db import failure


__all__ = (
    "carryout",
    "Transaction",
    "DryTransaction",
    "TransactionGroup",
    "DryTransactionGroup",
)


# pylint: disable=W0703,C0302,C0103
mlogger = get_logger(__name__)


DEFAULT_TRANSACTION_NAME = "pyRevit Transaction"


class Transaction:
    """Adds a context manager around Revit Transaction object.

    Runs `Transaction.Start()` and `Transaction.Commit()`
    before and after the context.
    Automatically rolls back if exception is raised.

    ```python
        with Transaction('Move Wall'):
            wall.DoSomething()

        with Transaction('Move Wall', doc, clear_after_rollback=False, show_error_dialog=False, swallow_errors=False, log_errors=True, nested=False) as action:
            wall.DoSomething()
            assert action.status == ActionStatus.Started  # True
            assert action.status == ActionStatus.Committed    # True
        ```

    Note:
        `failures_preprocessor` takes any `DB.IFailuresPreprocessor` and wins
        over `swallow_errors`. Both are ignored when the transaction runs as a
        `SubTransaction` inside an already open transaction.

    Note:
        Leaving the context does not raise when Revit refuses the commit. If
        the commit raises, the transaction is rolled back and the error is
        logged; a commit that only returns a rolled back status is not logged.
        Read `committed` after the `with` block to tell whether Revit kept the
        changes, and `commit_status` for what Revit answered.

    Warning:
        A script that runs several transactions in one command needs
        `show_error_dialog=True`. Without it Revit resolves failures after
        `Commit` has returned: `commit_status` is `Pending`, and if the user
        then cancels the error dialog, every later transaction of the command
        fails to start. Inside a `TransactionGroup` this has crashed Revit.
    """

    def __init__(
        self,
        name=None,
        doc=None,
        clear_after_rollback=False,
        show_error_dialog=False,
        swallow_errors=False,
        log_errors=True,
        nested=False,
        failures_preprocessor=None,
    ):
        doc = doc or DOCS.doc
        # create nested transaction if one is already open
        if doc.IsModifiable or nested:
            self._rvtxn = DB.SubTransaction(doc)
        else:
            self._rvtxn = DB.Transaction(
                doc, name if name else DEFAULT_TRANSACTION_NAME
            )
            self._fhndlr_ops = self._rvtxn.GetFailureHandlingOptions()
            self._fhndlr_ops = self._fhndlr_ops.SetClearAfterRollback(
                clear_after_rollback
            )
            self._fhndlr_ops = self._fhndlr_ops.SetForcedModalHandling(
                show_error_dialog
            )
            if not failures_preprocessor and swallow_errors:
                failures_preprocessor = failure.FailureSwallower()
            if failures_preprocessor:
                self._fhndlr_ops = self._fhndlr_ops.SetFailuresPreprocessor(
                    failures_preprocessor
                )
            self._rvtxn.SetFailureHandlingOptions(self._fhndlr_ops)
        self._logerror = log_errors
        self._committed = False
        self._commit_status = None

    def __enter__(self):
        self._committed = False
        self._commit_status = None
        self._rvtxn.Start()
        return self

    def __exit__(self, exception, exception_value, traceback):
        if exception:
            self._rvtxn.RollBack()
            if self._logerror:
                mlogger.error(
                    "Error in Transaction Context. Rolling back changes. | %s:%s",
                    exception,
                    exception_value,
                )
        else:
            try:
                self._commit_status = self._rvtxn.Commit()
                self._committed = self._commit_status == DB.TransactionStatus.Committed
            except Exception as errmsg:
                self._rvtxn.RollBack()
                if self._logerror:
                    mlogger.error(
                        "Error in Transaction Commit. Rolling back changes. | %s",
                        errmsg,
                    )
        self._rvtxn.Dispose()

    @property
    def name(self):
        if hasattr(self._rvtxn, "GetName"):
            return self._rvtxn.GetName()

    @name.setter
    def name(self, new_name):
        if hasattr(self._rvtxn, "SetName"):
            return self._rvtxn.SetName(new_name)

    @property
    def committed(self):
        """Whether the last run of the context ended with Revit keeping its changes.

        False before the context ends, after a rollback, after an exception in
        the body, and when a failures preprocessor answered with a rollback.
        For a nested `SubTransaction`, True only means it joined the enclosing
        transaction, which can still be rolled back.
        """
        return self._committed

    @property
    def commit_status(self):
        """The `DB.TransactionStatus` that `Commit` returned in the last run.

        None before the context ends, and when the context rolled back because
        of an exception. `Pending` means Revit has not yet decided: the user can
        still cancel the changes in a failure dialog.
        """
        return self._commit_status

    @property
    def status(self):
        return self._rvtxn.GetStatus()

    def has_started(self):
        return self._rvtxn.HasStarted()

    def has_ended(self):
        return self._rvtxn.HasEnded()


class DryTransaction(Transaction):
    """Wrapper to a transaction that doesn't commit anything (dry-run)."""

    def __exit__(self, exception, exception_value, traceback):
        self._rvtxn.RollBack()
        self._rvtxn.Dispose()


class TransactionGroup:
    """Transactions group with context manager."""

    def __init__(self, name=None, doc=None, assimilate=True, log_errors=True):
        self._rvtxn_grp = DB.TransactionGroup(
            doc or DOCS.doc, name if name else DEFAULT_TRANSACTION_NAME
        )
        self.assimilate = assimilate
        self._logerror = log_errors

    def __enter__(self):
        self._rvtxn_grp.Start()
        return self

    def __exit__(self, exception, exception_value, traceback):
        if exception:
            self._rvtxn_grp.RollBack()
            if self._logerror:
                mlogger.error(
                    "Error in TransactionGroup Context. Rolling back changes. | %s:%s",
                    exception,
                    exception_value,
                )
        else:
            try:
                if self.assimilate:
                    self._rvtxn_grp.Assimilate()
                else:
                    self._rvtxn_grp.Commit()
            except Exception as errmsg:
                self._rvtxn_grp.RollBack()
                if self._logerror:
                    mlogger.error(
                        "Error in TransactionGroup Commit. Rolling back changes. | %s",
                        errmsg,
                    )
        self._rvtxn_grp.Dispose()

    @property
    def name(self):
        return self._rvtxn_grp.GetName()

    @name.setter
    def name(self, new_name):
        return self._rvtxn_grp.SetName(new_name)

    @property
    def status(self):
        return self._rvtxn_grp.GetStatus()

    def has_started(self):
        return self._rvtxn_grp.HasStarted()

    def has_ended(self):
        return self._rvtxn_grp.HasEnded()


class DryTransactionGroup(TransactionGroup):
    """Transaction group that always rolls back, even when its body succeeds.

    Transactions inside it commit normally, so `DocumentChanged` fires and
    their effects can be inspected, then the whole group is discarded.

    Invariant:
        The document is left exactly as it was before the group started.
    """

    def __exit__(self, exception, exception_value, traceback):
        try:
            self._rvtxn_grp.RollBack()
        finally:
            self._rvtxn_grp.Dispose()


def carryout(name, doc=None):
    """Transaction Decorator.

    Decorate any function with ``@doc.carryout('Txn name')``
    and the funciton will run within an Transaction context.

    Args:
        name (str): Name of the Transaction
        doc (Document): Revit document

    ```python
    @doc.carryout('Do Something')
    def set_some_parameter(wall, value):
        wall.parameters['Comments'].value = value


    set_some_parameter(wall, value)
    ```
    """
    from functools import wraps

    def wrap(f):
        @wraps(f)
        def wrapped_f(*args, **kwargs):
            with Transaction(name, doc=doc):
                return_value = f(*args, **kwargs)
            return return_value

        return wrapped_f

    return wrap
