# -*- coding: utf-8 -*-
"""Routes HTTP Server."""

# pylint: disable=import-error,invalid-name,broad-except
# pylint: disable=missing-docstring
import sys
import traceback
import json
import threading
import time

from pyrevit.api import UI
from pyrevit.coreutils import get_exception_message
from pyrevit.coreutils.logger import get_logger
from pyrevit.compat import PY3
from pyrevit.compat import PY2
from pyrevit.compat import urlparse

if PY3:
    from urllib.parse import parse_qs
else:
    from urlparse import parse_qs

from pyrevit.routes.server import exceptions as excp
from pyrevit.routes.server import base
from pyrevit.routes.server import handler
from pyrevit.routes.server import router

if PY3:
    from http.server import BaseHTTPRequestHandler, HTTPServer
    from socketserver import ThreadingMixIn
else:
    from BaseHTTPServer import BaseHTTPRequestHandler, HTTPServer
    from SocketServer import ThreadingMixIn


mlogger = get_logger(__name__)


def _utf8_decode(value):
    """Decode raw utf-8 byte strings left by Python 2 percent-decoding."""
    if isinstance(value, str):
        return value.decode("utf-8")
    return value


def _decode_utf8_params(params):
    """Decode utf-8 keys and values of a parsed query params dictionary."""
    decoded = {}
    for key, value in params.items():
        if isinstance(value, list):
            decoded[_utf8_decode(key)] = [_utf8_decode(v) for v in value]
        else:
            decoded[_utf8_decode(key)] = _utf8_decode(value)
    return decoded


API_REQUEST_TIMEOUT = 30.0


class HttpRequestHandler(BaseHTTPRequestHandler):
    """HTTP Requests Handler."""

    def log_message(self, message_format, *args):
        """Log request messages through pyRevit's logger."""
        mlogger.debug(
            "Routes request from %s | %s",
            self.client_address[0],
            message_format % args,
        )

    def _parse_api_path(self):
        url_parts = urlparse(self.path)
        if url_parts:
            levels = url_parts.path.split("/")
            # host:ip/<api_name>/<route>/.../.../...
            if levels and len(levels) >= 2:
                api_name = levels[1]
                if len(levels) > 2:
                    api_path = "/" + "/".join(levels[2:])
                else:
                    api_path = "/"
                query_string = url_parts.query
                return api_name, api_path, query_string
        return None, None, None

    def _parse_request_info(self):
        # find the app
        api_name, api_path, query_string = self._parse_api_path()  # type: str, str, str
        if not api_name:
            raise excp.APINotDefinedException(api_name)
        return api_name, api_path, query_string

    def _find_route_handler(self, api_name, path, method):
        route, route_handler = router.get_route_handler(
            api_name=api_name, path=path, method=method
        )
        if not route_handler:
            raise excp.RouteHandlerNotDefinedException(api_name, path, method)
        return route, route_handler

    def _prepare_request(self, route, path, method, query_string=None):
        """Build the request passed to the route handler.

        Note:
            A JSON body must be UTF-8, as RFC 8259 requires. It is decoded
            before parsing because IronPython 3.4's ``json`` rejects bytes, and
            as ``utf-8-sig`` because CPython's accepts bytes that start with a
            byte order mark.
        """
        # process request data
        data = None
        content_length = self.headers.get("content-length")  # type: str
        if content_length and content_length.isnumeric():
            data = self.rfile.read(int(content_length))
            # format data
            content_type_header = self.headers.get("content-type")
            if content_type_header:
                content_type = content_type_header.split(";")[0].strip()
                if content_type == "application/json":
                    data = json.loads(data.decode("utf-8-sig"))

        # parse query string into a dictionary
        query_params = {}
        if query_string:
            # parse_qs returns lists for values; flatten single values to strings
            parsed = parse_qs(query_string)
            query_params = {k: v[0] if len(v) == 1 else v for k, v in parsed.items()}
            if PY2:
                query_params = _decode_utf8_params(query_params)

        request = base.Request(
            path=path,
            method=method,
            data=data,
            params=router.extract_route_params(route.pattern, path),
            query_params=query_params,
        )
        for key, value in self.headers.items():
            request.add_header(key, value)
        return request

    def _call_host_event(self, item):
        """Enqueue and raise, returning only a server rejection or None."""
        dispatcher = self.server.request_handler
        rejection = dispatcher.enqueue(item)
        if rejection is not None:
            return rejection
        rejection = None
        try:
            result = dispatcher.raise_event()
            if result == UI.ExternalEventRequest.Denied:
                rejection = excp.RouteHandlerDeniedException(item.request)
            elif result == UI.ExternalEventRequest.TimedOut:
                rejection = excp.RouteHandlerTimedOutException(item.request)
        except Exception as event_error:
            rejection = excp.RouteHandlerDeniedException(
                item.request, message=get_exception_message(event_error)
            )
        if rejection is not None and dispatcher.cancel(item, rejection):
            return rejection
        return None

    def _call_host_event_sync(self, request, route_handler):
        """Reject queued work only after the dispatcher stops making progress.

        Once Execute takes the item, wait for its actual result: returning a
        timeout cannot cancel a running handler or its changes to the model.
        """
        item = handler.RequestWorkItem(request, route_handler)
        self._call_host_event(item)
        dispatcher = self.server.request_handler
        while not item.event.is_set():
            progress_count = dispatcher.progress_count()
            if item.event.wait(API_REQUEST_TIMEOUT):
                break
            if dispatcher.progress_count() != progress_count:
                continue
            if dispatcher.progress.wait(API_REQUEST_TIMEOUT):
                continue
            if dispatcher.cancel(
                item, excp.RouteHandlerTimedOutException(request), progress_count
            ):
                break
            if dispatcher.progress_count() != progress_count:
                continue
            item.event.wait()
            break
        return item.response

    def _write_response(self, response):
        r = handler.RequestHandler.parse_response(response)
        self.send_response(r.status)
        body = r.data if r.data is not None else "\n"
        if isinstance(body, str):
            body = body.encode("utf-8")
        elif not isinstance(body, bytes):
            body = str(body).encode("utf-8")

        self.send_header("Content-Length", str(len(body)))
        if r.headers:
            for key, value in r.headers.items():
                if str(key).lower() == "content-length":
                    continue
                self.send_header(key, value)
        self.end_headers()
        # sending \n if no data otherwise Postman panics for some reason
        self.wfile.write(body)

    def _handle_route(self, method):
        # process the given url and find API and route
        api_name, path, query_string = self._parse_request_info()

        # find the handler function registered by the API and route
        route, route_handler = self._find_route_handler(api_name, path, method)

        # prepare a request obj to be passed to registered handler
        request = self._prepare_request(route, path, method, query_string)

        # if handler has uiapp in arguments, run in host api context
        if handler.RequestHandler.wants_api_context(route_handler):
            if request.callback_url:
                item = handler.RequestWorkItem(request, route_handler)
                rejection = self._call_host_event(item)
                if rejection is not None:
                    self._write_response(rejection)
                else:
                    self._write_response(base.Response(status=base.NO_CONTENT))
            else:
                self._write_response(self._call_host_event_sync(request, route_handler))
        # otherwise run here
        else:
            # now run the method, and gret response
            response = handler.RequestHandler.run_handler(
                handler=route_handler,
                kwargs=handler.RequestHandler.prepare_handler_kwargs(
                    request=request, handler=route_handler
                ),
            )
            # prepare response
            self._write_response(response)

    def _process_request(self, method):
        # this method is wrapping the actual handler and is
        # catching all the excp
        try:
            self._handle_route(method=method)
        except Exception as ex:
            # get exception info
            exc_type, exc_value, exc_tb = sys.exc_info()
            # go back one frame to grab exception stack from handler
            # and grab traceback lines
            tb_report = "".join(traceback.format_tb(exc_tb)[1:])
            self._write_response(
                excp.ServerException(
                    message=get_exception_message(ex),
                    exception_type=exc_type,
                    exception_traceback=tb_report,
                )
            )

    # CRUD Methods ------------------------------------------------------------
    # create
    def do_POST(self):
        self._process_request(method="POST")

    # read
    def do_GET(self):
        self._process_request(method="GET")

    # update
    def do_PUT(self):
        self._process_request(method="PUT")

    # delete
    def do_DELETE(self):
        self._process_request(method="DELETE")

    # rest of standard http methods -------------------------------------------
    # https://developer.mozilla.org/en-US/docs/Web/HTTP/Methods
    def do_HEAD(self):
        self._process_request(method="HEAD")

    def do_CONNECT(self):
        self._process_request(method="CONNECT")

    def do_OPTIONS(self):
        self._process_request(method="OPTIONS")

    def do_TRACE(self):
        self._process_request(method="TRACE")

    def do_PATCH(self):
        self._process_request(method="PATCH")


class ThreadedHttpServer(ThreadingMixIn, HTTPServer):
    """Threaded HTTP server.

    Requests are served on threads that are never STA, while pyRevit directs
    stdout and stderr to its script output console, a WPF window that can only
    be created on Revit's STA UI thread. An exception escaping one of these
    threads is printed there and terminates the Revit process, so nothing here
    may write to stderr and no exception may leave a thread.

    Request threads are daemons and are not joined on close, because a request
    in flight when the session is reloaded must not hold the host: they are
    abandoned with the process, and ``server_close()`` runs on whatever thread
    collects the server, including a session reload that is waiting on it.
    """

    allow_reuse_address = True

    daemon_threads = True
    block_on_close = False

    def handle_error(self, request, client_address):
        """Report a failed request without writing to stderr.

        See the class docstring for why stderr is unsafe here.

        Note:
            Called outside an ``except`` block there is no exception to format,
            and IronPython 3's ``traceback.format_exc()`` raises on that instead
            of returning a placeholder, so the traceback is only formatted when
            one is active.

        Args:
            request: The request being processed.
            client_address (tuple): Client address the request came from.
        """
        error_type, error, error_traceback = sys.exc_info()
        if error_type is None:
            details = "no active exception"
        else:
            details = "".join(
                traceback.format_exception(error_type, error, error_traceback)
            )
        mlogger.debug("Routes request error | %s | %s", client_address, details)

    def process_request_thread(self, request, client_address):
        """Serve a request, letting no exception escape the thread.

        Stopping the server closes sockets while requests are still in flight,
        so the per-request cleanup can raise. The inherited implementation
        leaves that path unguarded, and an exception escaping here terminates
        Revit for the reason given in the class docstring.

        Args:
            request: The request to process.
            client_address (tuple): Client address the request came from.
        """
        try:
            self.finish_request(request, client_address)
        except Exception:
            try:
                self.handle_error(request, client_address)
            except Exception:
                mlogger.debug(
                    "Routes handle_error failed | %s | %s",
                    client_address,
                    traceback.format_exc(),
                )
        finally:
            try:
                self.shutdown_request(request)
            except Exception:
                mlogger.debug(
                    "Routes request cleanup error | %s | %s",
                    client_address,
                    traceback.format_exc(),
                )

    def shutdown(self):
        """Stop the accept loop, and always release the listening socket.

        The socket release is in a ``finally`` because the inherited shutdown
        waits for the accept loop to acknowledge, which is the step that fails
        when the socket is already gone - and a socket left bound is the port a
        reloaded session cannot rebind.
        """
        try:
            HTTPServer.shutdown(self)
        finally:
            try:
                self.socket.close()
            except Exception:
                mlogger.debug(
                    "Routes listening socket close failed | %s",
                    traceback.format_exc(),
                )


class RoutesServer(object):
    """Route server thread handler.

    It runs an HTTP server on the given host and port.

    Args:
        host (str): host
        port (int): port
    """

    def __init__(self, host, port):
        request_handler = handler.RequestHandler()
        external_event = UI.ExternalEvent.Create(request_handler)
        request_handler.external_event = external_event
        try:
            self.server = ThreadedHttpServer((host, port), HttpRequestHandler)
        except Exception:
            request_handler.stop()
            raise
        self.server.request_handler = request_handler
        self.server.external_event = external_event
        self.host = host
        self.port = port
        self.server_thread = None
        self.start()

    def __str__(self):
        return "Routes server is listening on http://%s:%s" % (
            self.host or "0.0.0.0",
            self.port,
        )

    def __repr__(self):
        return "<RoutesServer @ http://%s:%s>" % (self.host or "0.0.0.0", self.port)

    @property
    def is_running(self):
        """Check if the accept loop is still up.

        Returns:
            (bool): True if the server is accepting requests.
        """
        return self.server_thread is not None and self.server_thread.is_alive()

    def start(self):
        """Start the accept loop, at most once, on a guarded thread.

        Activation starts each server more than once, which left a second
        accept loop running against the same socket that nothing tracked and
        shutdown never joined. The thread is guarded because an exception
        escaping it terminates Revit; see the ``ThreadedHttpServer`` docstring.
        """
        if self.is_running:
            return

        def serve_forever_guarded():
            try:
                self.server.serve_forever()
            except Exception:
                mlogger.debug("Routes server loop exited | %s", traceback.format_exc())

        self.server_thread = threading.Thread(target=serve_forever_guarded)
        self.server_thread.daemon = True
        self.server_thread.start()

    def waitForThread(self, timeout=5.0):
        """Join the accept loop thread, reporting a loop that outlives the wait.

        Args:
            timeout (float): seconds to wait for the accept loop to finish.
        """
        if self.server_thread is None:
            return
        self.server_thread.join(timeout)
        if self.server_thread.is_alive():
            mlogger.error(
                "Routes accept loop on port %s did not stop within %s seconds",
                self.port,
                timeout,
            )

    def request_shutdown(self, timeout):
        """Ask the accept loop to stop, without waiting on it indefinitely.

        ``BaseServer.shutdown`` sets the shutdown flag and then blocks until the
        accept loop acknowledges it, with no timeout of its own. That wait is
        the one unbounded step left in a teardown the host runs on a worker
        thread, so it is issued on its own daemon thread and given the same
        bound as the join that follows. A loop that never acknowledges is
        abandoned rather than waited for: the thread is a daemon, and the socket
        is closed on the way out either way, which is what stops a wedged loop
        in the end.

        A failure is contained inside the thread, because an exception leaving a
        thread is printed to stderr by the runtime, which this class may not do.

        Args:
            timeout (float): seconds to wait for the loop to acknowledge.
        """

        def request_stop():
            try:
                self.server.shutdown()
            except Exception:
                mlogger.error(
                    "Routes server shutdown failed | %s", traceback.format_exc()
                )

        requester = threading.Thread(target=request_stop)
        requester.daemon = True
        requester.start()
        requester.join(timeout)
        if requester.is_alive():
            mlogger.error(
                "Routes accept loop on port %s did not acknowledge shutdown within "
                "%s seconds",
                self.port,
                timeout,
            )

    def stop(self, timeout=5.0):
        """Stop serving and release the port. Never raises, never waits longer than ``timeout``.

        This runs while a session is being reloaded or torn down, so a failure
        here would be reported through the output console and, unhandled on a
        worker thread, terminate Revit (see ``ThreadedHttpServer``). Every
        failure is logged instead.

        The two waits share one budget. The shutdown request and the join that
        follows are given the time the first one did not use, so a wedged accept
        loop delays the reload by at most ``timeout`` in total rather than once
        per wait.

        Args:
            timeout (float): seconds to wait, in total, for the accept loop to finish.
        """
        deadline = time.time() + timeout
        try:
            self.server.request_handler.stop()
        except Exception:
            mlogger.error(
                "Routes request queue stop failed | %s", traceback.format_exc()
            )
        try:
            if self.is_running:
                self.request_shutdown(timeout)
        except Exception:
            mlogger.error(
                "Routes server shutdown request failed | %s", traceback.format_exc()
            )

        try:
            self.server.server_close()
        except Exception:
            mlogger.error("Routes server close failed | %s", traceback.format_exc())

        self.waitForThread(max(0.0, deadline - time.time()))
        self.server_thread = None
        mlogger.debug("Routes server stopped | %s", self)
