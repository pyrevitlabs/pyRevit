# -*- coding: utf-8 -*-
"""Unregister DirectContext3D and temporary graphics servers from the Revit session.

The servers are registered with the running Revit, not stored in the model, so a
removed server comes back when its add-in registers it again.
"""

from pyrevit import forms, script
from pyrevit import HOST_APP
from pyrevit import revit
from pyrevit.api import ExternalService as es
from pyrevit.coreutils import applocales, escape_for_output

logger = script.get_logger()
output = script.get_output()

RESOURCES = script.get_bundle_file("resources.xaml")


def _t(key):
    return applocales.get_locale_string_from_xaml(RESOURCES, key)


def _call_or_default(getter, default):
    try:
        return getter() or default
    except Exception:
        return default


class ServerOption(object):
    def __init__(self, service_key, service, server_id):
        self.service_key = service_key
        self.service = service
        self.server_id = server_id
        server = service.GetServer(server_id)
        if server:
            self.server_name = _call_or_default(server.GetName, _t("unnamed_server"))
            self.description = _call_or_default(
                server.GetDescription, _t("no_description")
            )
        else:
            self.server_name = _t("unknown_server")
            self.description = _t("no_description")

    def __str__(self):
        return "[{}]  {}  |  {}  |  {}".format(
            self.service_key, self.server_name, self.description, self.server_id
        )


def get_services():
    """Return (short key, ExternalService) pairs for the services the tool clears.

    TemporaryGraphicsHandlerService exists from Revit 2022 on.
    """
    builtin_services = es.ExternalServices.BuiltInExternalServices
    service_ids = [("DirectContext3D", builtin_services.DirectContext3DService)]
    if HOST_APP.is_newer_than(2021):
        service_ids.append(
            ("TemporaryGraphics", builtin_services.TemporaryGraphicsHandlerService)
        )
    services = []
    for service_key, service_id in service_ids:
        try:
            service = es.ExternalServiceRegistry.GetService(service_id)
        except Exception:
            logger.exception("Could not resolve the %s service.", service_key)
            continue
        if service:
            services.append((service_key, service))
        else:
            logger.debug("Service unavailable: %s", service_key)
    return services


def collect_options(service_key, service):
    try:
        active_ids = list(service.GetActiveServerIds())
    except Exception:
        logger.exception("Could not read the active servers of %s.", service_key)
        return []
    options = []
    for server_id in active_ids:
        try:
            options.append(ServerOption(service_key, service, server_id))
        except Exception:
            logger.exception("Could not read server %s.", server_id)
    return options


def remove_server(option):
    try:
        if not option.service.IsRegisteredServerId(option.server_id):
            return _t("result_not_registered")
        option.service.RemoveServer(option.server_id)
    except Exception:
        logger.exception("Could not remove server %s.", option.server_id)
        return _t("result_failed")
    return _t("result_removed")


def main():
    options = []
    for service_key, service in get_services():
        options.extend(collect_options(service_key, service))
    if not options:
        forms.alert(_t("no_servers"), exitscript=True)

    picked = forms.SelectFromList.show(
        options,
        title=_t("select_title"),
        multiselect=True,
        button_name=_t("select_button"),
    )
    if not picked:
        script.exit()

    rows = [
        [
            option.service_key,
            escape_for_output(option.server_name),
            escape_for_output(option.description),
            str(option.server_id),
            remove_server(option),
        ]
        for option in picked
    ]
    if revit.uidoc:
        revit.uidoc.RefreshActiveView()
    output.print_table(
        rows,
        title=_t("report_title"),
        columns=[
            _t("column_service"),
            _t("column_server"),
            _t("column_description"),
            _t("column_id"),
            _t("column_result"),
        ],
    )


if __name__ == "__main__":
    main()
