import ast
import unittest
from pathlib import Path


ALGORITHM_PATH = (
    Path(__file__).resolve().parents[2]
    / "Algorithm.Python"
    / "KerasNeuralNetworkAlgorithm.py"
)


class KerasModelKeyTests(unittest.TestCase):
    def get_model_key(self, method_name):
        tree = ast.parse(ALGORITHM_PATH.read_text(encoding="utf-8"))
        algorithm_class = next(
            node
            for node in tree.body
            if isinstance(node, ast.ClassDef)
            and node.name == "KerasNeuralNetworkAlgorithm"
        )
        method = next(
            node
            for node in algorithm_class.body
            if isinstance(node, ast.FunctionDef) and node.name == method_name
        )
        key_assignment = next(
            node
            for node in ast.walk(method)
            if isinstance(node, ast.Assign)
            and any(
                isinstance(target, ast.Name) and target.id == "key"
                for target in node.targets
            )
        )
        expression = ast.Expression(body=key_assignment.value)
        ast.fix_missing_locations(expression)
        return eval(
            compile(expression, str(ALGORITHM_PATH), "eval"),
            {"__builtins__": {}},
            {"symbol": "SPY"},
        )

    def test_save_and_load_use_the_same_object_store_key(self):
        save_key = self.get_model_key("on_end_of_algorithm")
        load_key = self.get_model_key("initialize")

        self.assertEqual(save_key, "SPY_model.keras")
        self.assertEqual(load_key, save_key)


if __name__ == "__main__":
    unittest.main()
