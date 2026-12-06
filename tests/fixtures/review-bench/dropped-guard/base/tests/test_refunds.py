from store.refunds import refund_amount


def test_cancelled_order_is_refunded_in_full():
    assert refund_amount({"status": "cancelled", "total": 40.0}) == 40.0
