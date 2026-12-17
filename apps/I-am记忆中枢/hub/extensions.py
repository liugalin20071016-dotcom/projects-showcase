"""Future extension contracts. Nothing here launches agents or reveals secrets."""
from dataclasses import dataclass
from typing import Protocol


@dataclass(frozen=True)
class CredentialRef:
    id: str
    provider: str
    reference: str
    purpose: str
    project_id: str


class SecretProvider(Protocol):
    def describe(self, credential: CredentialRef) -> dict: ...
    def check_access(self, agent_id: str, credential: CredentialRef, operation: str) -> bool: ...
    def execute_with(self, credential: CredentialRef, operation_id: str, approval_id: str) -> dict: ...
    # No get_secret / reveal / arbitrary shell-command interface.


class AgentRunner(Protocol):
    def submit(self, task_id: str, project_id: str, agent_id: str, input_refs: list[str]) -> str: ...
    def status(self, run_id: str) -> dict: ...
    def cancel(self, run_id: str) -> None: ...
