"""Refunds. A shipped order is refunded through a return, never directly."""


def refund_amount(order):
    if order["status"] == "shipped":
        return 0.0
    if order["status"] == "cancelled":
        return order["total"]
    return 0.0
